using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;

namespace UnityCLIExtensions.VFX.Tests
{
    /// <summary>A system's simulation space is set on a context, and a missed nested slot lists the dotted paths.</summary>
    public class VfxSpaceAndSlotPathTests
    {
        private const string Folder = "Assets/CliExtVfxSpaceTests";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "CliExtVfxSpaceTests");
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        private static string Fails(string path, VfxOp op)
        {
            bool ok = VfxGraphOps.TryApplyAll(VfxGraphDocument.Open(path), new[] { op }, new List<object>(), out _, out string error);
            Assert.IsFalse(ok, $"{op.op} succeeded");
            return error;
        }

        [Test]
        public void SetSpace_OnAContext_SetsTheWholeSystem_AndASpawnerHasNone()
        {
            VfxGraphDocument doc = VfxGraphDocument.Create($"{Folder}/Space_{Guid.NewGuid():N}.vfx");
            VfxGraphOps.ApplyAll(doc, new[]
            {
                new VfxOp { op = "add", kind = "context", type = "Spawn", @as = "sp" },
                new VfxOp { op = "add", kind = "context", type = "Context/Common/Initialize Particle", @as = "init" },
                new VfxOp { op = "add", kind = "context", type = "Update Particle", @as = "upd" },
                new VfxOp { op = "link", from = "$init", to = "$upd" },
                new VfxOp { op = "set", id = "$init", space = "World" },
            });
            doc.Save();

            doc = VfxGraphDocument.Open(doc.path);
            var models = doc.ListModels().ToList();
            string init = models.Single(m => m.type == "VFXBasicInitialize").id;
            string spawn = models.Single(m => m.type == "VFXBasicSpawner").id;
            string update = models.Single(m => m.type == "VFXBasicUpdate").id;
            Assert.AreEqual("World", doc.SpaceOf(init), "Saved with the graph.");
            Assert.AreEqual("World", doc.SpaceOf(update), "The system's other contexts share it.");

            // The other spelling: "setting":"space" with the value, on another context of the same system.
            var results = new List<object>();
            Assert.IsTrue(VfxGraphOps.TryApplyAll(doc, new[] { new VfxOp { op = "set", id = update, setting = "space", value = "Local" } }, results, out _, out string error), error);
            doc.Save();
            doc = VfxGraphDocument.Open(doc.path);
            Assert.AreEqual("Local", doc.SpaceOf(init));

            StringAssert.Contains("has no simulation space", Fails(doc.path, new VfxOp { op = "set", id = spawn, space = "World" }));
            StringAssert.Contains("isn't a space", Fails(doc.path, new VfxOp { op = "set", id = init, space = "Sideways" }));
            StringAssert.Contains("Local or World", Fails(doc.path, new VfxOp { op = "set", id = init, space = "None" }));
        }

        [Test]
        public void AMissedNestedSlot_ListsTheDottedPaths()
        {
            VfxGraphDocument doc = VfxGraphDocument.Create($"{Folder}/Slots_{Guid.NewGuid():N}.vfx");
            VfxGraphOps.ApplyAll(doc, new[]
            {
                new VfxOp { op = "add", kind = "context", type = "Context/Common/Initialize Particle", @as = "init" },
                new VfxOp { op = "add", kind = "block", type = "Position Shape/Set Position Shape Sphere", context = "$init" },
            });
            doc.Save();
            doc = VfxGraphDocument.Open(doc.path);
            string block = doc.ListModels().Single(m => m.kind == "block").id;

            string error = Fails(doc.path, new VfxOp { op = "set", id = block, slot = "arcSphere_sphere_radius", value = "1" });
            StringAssert.Contains("arcSphere.sphere.radius", error);
            error = Fails(doc.path, new VfxOp { op = "set", id = block, slot = "arcSphere.radius", value = "1" });
            StringAssert.Contains("Slot 'arcSphere' has no field 'radius'", error);
            StringAssert.Contains("arcSphere.sphere.radius", error);

            var results = new List<object>();
            Assert.IsTrue(VfxGraphOps.TryApplyAll(VfxGraphDocument.Open(doc.path), new[] { new VfxOp { op = "set", id = block, slot = "arcSphere.sphere.radius", value = "2" } }, results, out _, out error), error);
        }
    }
}
