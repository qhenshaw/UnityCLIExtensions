# Unity CLI Extensions: analyze a RenderDoc capture headlessly.
#
# Run inside RenderDoc's own Python (qrenderdoc.exe --python cliext-renderdoc-analyze.py), which has the renderdoc
# module built in. cliext.renderdoc analyze starts it with these environment variables:
#   RD_CAP       the .rdc to open
#   RD_OUT       the JSON report to write (images go next to it)
#   RD_OVERDRAW  "1" to measure quad overdraw on the opaque, transparent and prepass passes and save PNGs
#   RD_TOP       how many of the most expensive draws to list (default 15)
#
# The report: every pass of the frame in order (GPU time, draw count, triangles, output targets), the shadow work,
# the most expensive draws with their shader and targets, and the overdraw of each geometry pass. Passes are the
# children of URP's ExecuteRenderGraph marker when there is one, else the frame's top-level markers.
# It always ends with os._exit(0): qrenderdoc would otherwise stay open.

import json, os, traceback

OUT = os.environ.get("RD_OUT", "")
CAP = os.environ.get("RD_CAP", "")
OVERDRAW = os.environ.get("RD_OVERDRAW", "1") == "1"
TOP = int(os.environ.get("RD_TOP", "15") or "15")
report = {"capture": CAP, "ok": False, "passes": [], "shadows": [], "topDraws": [], "overdraw": [], "notes": []}


def write():
    try:
        with open(OUT, "w", encoding="utf-8") as f:
            json.dump(report, f, indent=1)
    except Exception:
        pass


try:
    import renderdoc as rd

    rd.InitialiseReplay(rd.GlobalEnvironment(), [])
    cap = rd.OpenCaptureFile()
    result = cap.OpenFile(CAP, "", None)
    if result != rd.ResultCode.Succeeded:
        raise RuntimeError("Couldn't open the capture: %s" % str(result))
    if not cap.LocalReplaySupport():
        raise RuntimeError("This machine can't replay the capture (it was made on another graphics API or GPU vendor).")
    result, ctrl = cap.OpenCapture(rd.ReplayOptions(), None)
    if result != rd.ResultCode.Succeeded:
        raise RuntimeError("Couldn't replay the capture: %s" % str(result))

    sf = ctrl.GetStructuredFile()
    props = ctrl.GetAPIProperties()
    report["api"] = str(props.pipelineType).split(".")[-1]
    names = {r.resourceId: r.name for r in ctrl.GetResources()}
    texs = {t.resourceId: t for t in ctrl.GetTextures()}
    counters = ctrl.EnumerateCounters()
    dur = {}
    if rd.GPUCounter.EventGPUDuration in counters:
        dur = {r.eventId: r.value.d * 1000.0 for r in ctrl.FetchCounters([rd.GPUCounter.EventGPUDuration])}
    else:
        report["notes"].append("The GPU gives no per-event timings here, so times are 0.")

    def is_draw(a):
        return bool(a.flags & rd.ActionFlags.Drawcall)

    def is_work(a):
        return bool(a.flags & (rd.ActionFlags.Drawcall | rd.ActionFlags.Dispatch | rd.ActionFlags.Clear |
                               rd.ActionFlags.Copy | rd.ActionFlags.Resolve | rd.ActionFlags.MeshDispatch))

    def stats(a):
        t = dur.get(a.eventId, 0.0) if not a.children else 0.0
        d = 1 if is_draw(a) else 0
        tri = a.numIndices * max(1, a.numInstances) // 3 if d else 0
        for c in a.children:
            ct, cd, ctri = stats(c)
            t += ct; d += cd; tri += ctri
        return t, d, tri

    def last_draw(a):
        if not a.children:
            return a if is_draw(a) else None
        best = None
        for c in a.children:
            r = last_draw(c)
            if r is not None:
                best = r
        return best

    def leaves(a, path):
        if not a.children:
            yield a, path
        for c in a.children:
            yield from leaves(c, path + [c.GetName(sf)])

    def tex_text(rid):
        t = texs.get(rid)
        n = names.get(rid, str(rid))
        return "%s %dx%d %s" % (n, t.width, t.height, t.format.Name()) if t else n

    def targets_at(eid):
        try:
            ctrl.SetFrameEvent(eid, False)
            ps = ctrl.GetPipelineState()
            outs = [tex_text(o.resource) for o in ps.GetOutputTargets() if o.resource != rd.ResourceId.Null()]
            depth = ps.GetDepthTarget().resource
            if depth != rd.ResourceId.Null():
                outs.append("depth " + tex_text(depth))
            return outs
        except Exception as e:
            return ["(couldn't read: %s)" % e]

    def find(actions, name):
        for a in actions:
            if a.GetName(sf) == name:
                return a
            r = find(a.children, name)
            if r is not None:
                return r
        return None

    roots = ctrl.GetRootActions()
    graph = find(roots, "ExecuteRenderGraph")
    def is_pass(a):
        # Markers (with children) and real work; not the API's own bookkeeping calls (command list resets, render pass begin/end).
        n = a.GetName(sf)
        if n.startswith("=>") or (a.flags & (rd.ActionFlags.BeginPass | rd.ActionFlags.EndPass)):
            return False
        return bool(a.children) or is_work(a)

    pass_actions = [a for a in (graph.children if graph is not None else roots) if is_pass(a)]
    report["passSource"] = "ExecuteRenderGraph" if graph is not None else "top-level markers"

    total_ms = sum(stats(a)[0] for a in roots)
    report["frameGpuMs"] = round(total_ms, 3)
    report["frameDraws"] = sum(stats(a)[1] for a in roots)
    report["frameTriangles"] = sum(stats(a)[2] for a in roots)

    for a in pass_actions:
        t, d, tri = stats(a)
        ld = last_draw(a)
        report["passes"].append({
            "name": a.GetName(sf), "eventId": a.eventId, "gpuMs": round(t, 3), "draws": d, "triangles": tri,
            "targets": targets_at(ld.eventId) if ld is not None else [],
        })

    def walk_shadows(actions, path):
        for a in actions:
            n = a.GetName(sf)
            if "hadow" in n:
                t, d, tri = stats(a)
                report["shadows"].append({"name": " / ".join(path[-2:] + [n]), "eventId": a.eventId, "gpuMs": round(t, 3), "draws": d, "triangles": tri})
            else:
                walk_shadows(a.children, path + [n])
    walk_shadows(roots, [])

    # The most expensive draws and dispatches, with where they sit, their pixel shader and targets.
    work = []
    for r in roots:
        for leaf, path in leaves(r, [r.GetName(sf)]):
            if is_draw(leaf) or (leaf.flags & rd.ActionFlags.Dispatch):
                work.append((dur.get(leaf.eventId, 0.0), leaf, path))
    work.sort(key=lambda x: -x[0])
    for ms, leaf, path in work[:TOP]:
        entry = {"eventId": leaf.eventId, "gpuMs": round(ms, 3), "name": leaf.GetName(sf), "pass": " / ".join(path[-3:-1]),
                 "triangles": leaf.numIndices * max(1, leaf.numInstances) // 3 if is_draw(leaf) else 0}
        try:
            ctrl.SetFrameEvent(leaf.eventId, False)
            ps = ctrl.GetPipelineState()
            stage = rd.ShaderStage.Pixel if is_draw(leaf) else rd.ShaderStage.Compute
            entry["shader"] = names.get(ps.GetShader(stage), "?")
            entry["targets"] = targets_at(leaf.eventId) if is_draw(leaf) else []
            if is_draw(leaf):
                vp = ps.GetViewport(0)
                entry["viewport"] = "%dx%d" % (vp.width, vp.height)
        except Exception as e:
            entry["error"] = str(e)
        report["topDraws"].append(entry)

    if OVERDRAW:
        out_dir = os.path.dirname(OUT) or "."
        try:
            for p in report["passes"]:
                n = p["name"]
                if not ("paque" in n or "ransparent" in n or "Prepass" in n or "PrePass" in n or "GBuffer" in n):
                    continue
                a = next((x for x in pass_actions if x.eventId == p["eventId"]), None)
                ld = last_draw(a) if a is not None else None
                if ld is None:
                    continue
                ctrl.SetFrameEvent(ld.eventId, True)
                ps = ctrl.GetPipelineState()
                outs = [o.resource for o in ps.GetOutputTargets() if o.resource != rd.ResourceId.Null()]
                if not outs:
                    continue
                # A fresh output per pass, so one pass's overlay is never read for the next.
                output = ctrl.CreateOutput(rd.CreateHeadlessWindowingData(1920, 1080), rd.ReplayOutputType.Texture)
                disp = rd.TextureDisplay()
                disp.resourceId = outs[0]
                disp.overlay = rd.DebugOverlay.QuadOverdrawPass
                output.SetTextureDisplay(disp)
                output.Display()
                ov = output.GetDebugOverlayTexID()
                if ov == rd.ResourceId.Null():
                    report["notes"].append("No overdraw overlay for %s." % n)
                    output.Shutdown()
                    continue
                mm = ctrl.GetMinMax(ov, rd.Subresource(), rd.CompType.Typeless)
                hist = ctrl.GetHistogram(ov, rd.Subresource(), rd.CompType.Typeless, 0.0, 16.0, (True, False, False, False))
                total = float(sum(hist)) or 1.0
                width = 16.0 / len(hist)
                mean = sum((i + 0.5) * width * h for i, h in enumerate(hist)) / total
                over2 = sum(h for i, h in enumerate(hist) if (i + 0.5) * width >= 2.0) / total
                safe = "".join(ch if ch.isalnum() else "_" for ch in n) + "_%d" % ld.eventId
                png = os.path.join(out_dir, "overdraw_%s.png" % safe)
                color = os.path.join(out_dir, "color_after_%s.png" % safe)
                sv = rd.TextureSave(); sv.resourceId = ov; sv.destType = rd.FileType.PNG
                sv.comp.blackPoint = 0; sv.comp.whitePoint = 8
                ctrl.SaveTexture(sv, png)
                sv2 = rd.TextureSave(); sv2.resourceId = outs[0]; sv2.destType = rd.FileType.PNG
                ctrl.SaveTexture(sv2, color)
                report["overdraw"].append({"pass": n, "eventId": ld.eventId, "max": round(mm[1].floatValue[0], 2), "mean": round(mean, 2),
                                           "shadedTwiceOrMore": round(over2, 3), "image": png, "color": color})
                output.Shutdown()
        except Exception as e:
            report["notes"].append("Overdraw failed: %s" % e)

    ctrl.Shutdown()
    cap.Shutdown()
    report["ok"] = True
except Exception as e:
    report["error"] = str(e)
    report["trace"] = traceback.format_exc()

write()
os._exit(0)
