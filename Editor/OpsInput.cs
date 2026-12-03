using System;
using System.IO;
using Unity.Pipeline.Commands;

namespace UnityCLIExtensions
{
    /// <summary>
    /// Reads the ops of a batch edit from --ops or --ops-file, the same way for every command: exactly one of the two,
    /// else invalid usage (exit 2), before the command looks at its target.
    /// </summary>
    public static class OpsInput
    {
        public static bool TryRead(CommandContext cmd, string ops, string opsFile, out string json, out ExitCode failure)
        {
            json = null;
            failure = ExitCode.Success;
            bool hasOps = !string.IsNullOrWhiteSpace(ops);
            bool hasFile = !string.IsNullOrWhiteSpace(opsFile);
            if (hasOps && hasFile)
            {
                cmd.Fail("Pass --ops or --ops-file, not both.");
                failure = ExitCode.InvalidUsage;
                return false;
            }
            if (!hasOps && !hasFile)
            {
                cmd.Fail("Pass --ops (a JSON array of ops) or --ops-file (a file holding it; use it on Windows PowerShell 5.1, which drops the quotes inside inline JSON).");
                failure = ExitCode.InvalidUsage;
                return false;
            }
            if (hasFile)
            {
                try { json = File.ReadAllText(opsFile); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
                {
                    cmd.Fail($"Can't read --ops-file: {e.Message}");
                    failure = ExitCode.NotFound;
                    return false;
                }
                if (string.IsNullOrWhiteSpace(json))
                {
                    cmd.Fail($"--ops-file '{opsFile}' is empty.");
                    failure = ExitCode.InvalidUsage;
                    return false;
                }
            }
            else json = ops;
            json = StringifyValues(json);
            return true;
        }

        /// <summary>
        /// Every op reads its <c>value</c> as text, and JsonUtility reads a JSON array or object in a string field as
        /// empty. So a <c>"value"</c> written as JSON (a curve <c>[[0,1],[1,0]]</c>, a colour <c>[1,0,0,1]</c>, a
        /// struct <c>{...}</c>, a bare number or true/false) becomes a string holding that same JSON text.
        /// </summary>
        public static string StringifyValues(string json)
        {
            if (string.IsNullOrEmpty(json) || json.IndexOf("\"value\"", StringComparison.Ordinal) < 0) return json;
            var sb = new System.Text.StringBuilder(json.Length + 16);
            int i = 0;
            while (i < json.Length)
            {
                char c = json[i];
                if (c != '"') { sb.Append(c); i++; continue; }
                int end = SkipString(json, i);
                string literal = json.Substring(i, end - i);
                sb.Append(literal);
                i = end;
                if (literal != "\"value\"") continue;
                int j = i;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                if (j >= json.Length || json[j] != ':') continue;
                j++;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                if (j >= json.Length || json[j] == '"' || json[j] == 'n') continue; // a string already, or null
                int valueEnd = SkipValue(json, j);
                if (valueEnd <= j) continue;
                string raw = json.Substring(j, valueEnd - j).Trim();
                sb.Append(json, i, j - i);
                sb.Append('"').Append(raw.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ')).Append('"');
                i = valueEnd;
            }
            return sb.ToString();
        }

        private static int SkipString(string s, int start)
        {
            int i = start + 1;
            while (i < s.Length)
            {
                if (s[i] == '\\') { i += 2; continue; }
                if (s[i] == '"') return i + 1;
                i++;
            }
            return s.Length;
        }

        /// <summary>The end of the JSON value starting at <paramref name="start"/>: a balanced array or object, or a bare token.</summary>
        private static int SkipValue(string s, int start)
        {
            char c = s[start];
            if (c != '[' && c != '{')
            {
                int k = start;
                while (k < s.Length && s[k] != ',' && s[k] != '}' && s[k] != ']' && !char.IsWhiteSpace(s[k])) k++;
                return k;
            }
            int depth = 0, i = start;
            while (i < s.Length)
            {
                char ch = s[i];
                if (ch == '"') { i = SkipString(s, i); continue; }
                if (ch == '[' || ch == '{') depth++;
                else if (ch == ']' || ch == '}') { depth--; if (depth == 0) return i + 1; }
                i++;
            }
            return start; // unbalanced: leave it for the parser to report
        }
    }
}
