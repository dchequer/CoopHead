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

        /// <summary>True when stamped as an alpha/feature-branch build (e.g. "0.2.0-alpha.thin-guest.1a2b3c4").</summary>
        public static bool IsAlphaBuild(string version)
        {
            return !string.IsNullOrEmpty(version)
                && Normalize(version).IndexOf("-alpha.", StringComparison.OrdinalIgnoreCase) >= 0;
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

        /// <summary>SemVer-style comparison: numeric X.Y.Z, with prerelease (-...) sorting below release.</summary>
        public static int Compare(string a, string b)
        {
            string na = Normalize(a);
            string nb = Normalize(b);
            SplitPrerelease(na, out string coreA, out string preA);
            SplitPrerelease(nb, out string coreB, out string preB);

            string[] pa = coreA.Split('.');
            string[] pb = coreB.Split('.');
            for (int i = 0; i < 3; i++)
            {
                int x = i < pa.Length ? ParsePart(pa[i]) : 0;
                int y = i < pb.Length ? ParsePart(pb[i]) : 0;
                if (x != y)
                {
                    return x < y ? -1 : 1;
                }
            }

            if (preA.Length == 0 && preB.Length == 0)
            {
                return 0;
            }
            if (preA.Length == 0)
            {
                return 1;
            }
            if (preB.Length == 0)
            {
                return -1;
            }
            int cmp = string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase);
            return cmp < 0 ? -1 : (cmp > 0 ? 1 : 0);
        }

        private static void SplitPrerelease(string normalized, out string core, out string prerelease)
        {
            int dash = normalized.IndexOf('-');
            if (dash < 0)
            {
                core = normalized;
                prerelease = string.Empty;
            }
            else
            {
                core = normalized.Substring(0, dash);
                prerelease = normalized.Substring(dash + 1);
            }
        }

        /// <summary>
        /// Whether two players may play together. Release builds must match exactly; alpha builds must match
        /// the exact same branch+commit stamp; a dev build on either side is allowed for local testing.
        /// </summary>
        public static bool AreCompatible(string local, string remote)
        {
            if (IsDevBuild(local) || IsDevBuild(remote))
            {
                return true;
            }
            if (IsAlphaBuild(local) || IsAlphaBuild(remote))
            {
                return string.Equals(Normalize(local), Normalize(remote), StringComparison.OrdinalIgnoreCase);
            }
            return Compare(local, remote) == 0;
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
