using System;

namespace CoopHead.Core.Net
{
    /// <summary>
    /// CoopHead release versions ("0.1.6"). Release scripts stamp the plugin with -p:Version=X.Y.Z;
    /// an unstamped local build keeps the Directory.Build.props default and counts as a dev build.
    /// </summary>
    public static class ModVersion
    {
        public const string DevBuildVersion = "0.1.0";

        public static bool IsDevBuild(string version)
        {
            return string.IsNullOrEmpty(version) || Normalize(version) == DevBuildVersion;
        }

        /// <summary>Drops build metadata and a leading "v": "v0.1.6+abc" → "0.1.6".</summary>
        public static string Normalize(string version)
        {
            if (string.IsNullOrEmpty(version))
            {
                return string.Empty;
            }
            string v = version.Trim();
            if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                v = v.Substring(1);
            }
            int plus = v.IndexOf('+');
            if (plus >= 0)
            {
                v = v.Substring(0, plus);
            }
            return v;
        }

        /// <summary>Numeric X.Y.Z comparison; unparsable parts count as 0.</summary>
        public static int Compare(string a, string b)
        {
            string[] pa = Normalize(a).Split('.');
            string[] pb = Normalize(b).Split('.');
            for (int i = 0; i < 3; i++)
            {
                int x = i < pa.Length ? ParsePart(pa[i]) : 0;
                int y = i < pb.Length ? ParsePart(pb[i]) : 0;
                if (x != y)
                {
                    return x < y ? -1 : 1;
                }
            }
            return 0;
        }

        /// <summary>
        /// Whether two players may play together. Release builds must match exactly; a dev build on either
        /// side is allowed (developers testing local changes) and only logged.
        /// </summary>
        public static bool AreCompatible(string local, string remote)
        {
            return IsDevBuild(local) || IsDevBuild(remote) || Compare(local, remote) == 0;
        }

        private static int ParsePart(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length && char.IsDigit(s[i]); i++)
            {
                n = (n * 10) + (s[i] - '0');
            }
            return n;
        }

        /// <summary>
        /// Scans a GitHub Releases API JSON array and returns the highest published vX.Y.Z plugin version
        /// that is not a draft and includes coophead-manifest.json + CoopHead.Plugin.dll + CoopHead.Core.dll.
        /// Ignores launcher-only releases (e.g. launcher-vX.Y.Z).
        /// </summary>
        public static string FindNewestPublishedPluginVersion(string releasesJson)
        {
            if (string.IsNullOrEmpty(releasesJson))
            {
                return string.Empty;
            }

            string best = string.Empty;
            int depth = 0;
            int objStart = -1;
            bool inString = false;
            bool escaped = false;

            for (int i = 0; i < releasesJson.Length; i++)
            {
                char c = releasesJson[i];
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                }
                else if (c == '{')
                {
                    if (depth == 0)
                    {
                        objStart = i;
                    }
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0 && objStart >= 0)
                    {
                        string obj = releasesJson.Substring(objStart, i - objStart + 1);
                        string candidate = ExtractInstallablePluginVersion(obj);
                        if (candidate.Length > 0 && (best.Length == 0 || Compare(candidate, best) > 0))
                        {
                            best = candidate;
                        }
                        objStart = -1;
                    }
                }
            }

            return best;
        }

        private static string ExtractInstallablePluginVersion(string releaseJson)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(releaseJson, "\"draft\"\\s*:\\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                return string.Empty;
            }
            var tagMatch = System.Text.RegularExpressions.Regex.Match(releaseJson, "\"tag_name\"\\s*:\\s*\"v(\\d+\\.\\d+\\.\\d+)\"");
            if (!tagMatch.Success)
            {
                return string.Empty;
            }
            if (releaseJson.IndexOf("coophead-manifest.json", StringComparison.Ordinal) < 0 ||
                releaseJson.IndexOf("CoopHead.Plugin.dll", StringComparison.Ordinal) < 0 ||
                releaseJson.IndexOf("CoopHead.Core.dll", StringComparison.Ordinal) < 0)
            {
                return string.Empty;
            }
            return tagMatch.Groups[1].Value;
        }
    }
}
