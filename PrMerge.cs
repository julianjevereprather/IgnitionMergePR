// Reviewing, backing up, and merging pull requests from the selected GitHub repository into a local target folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Ignition
{
    sealed class LarpPrSummary
    {
        public int Number;
        public string Title = "";
        public string Author = "";
        public string State = "open";
        public string HtmlUrl = "";
        public string Body = "";
        public DateTime UpdatedAt;
        public List<string> Labels = new List<string>();
    }

    sealed class LarpPrFile
    {
        public string Filename = "";
        public string Status = ""; // added, modified, removed, renamed
        public int Additions;
        public int Deletions;
        public string Patch = "";

        public bool IsRustSource =>
            Filename.EndsWith(".rs", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith("Cargo.toml", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith("Cargo.lock", StringComparison.OrdinalIgnoreCase);

        public bool IsRuntimeAsset =>
            Filename.StartsWith("shader-replace/", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            Filename.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
    }

    sealed class PrMergeOutcome
    {
        public bool Success;
        public string Message = "";
        public string BackupZip;
        public bool NeedsCargoBuild;
    }

    static class PrMerge
    {
        // Entries written before repository support always belonged to LarpCity.
        const string LegacyPrRepo = GitHub.LarpCityRepo;

        internal static string RequireRepo(string repo)
        {
            repo = (repo ?? "").Trim();
            if (!Regex.IsMatch(repo, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") ||
                repo.Split('/').Any(part => part == "." || part == ".."))
                throw new ArgumentException("A GitHub repository in owner/name format is required.", nameof(repo));
            return repo;
        }
        const string BackupPrefix = "larp-pr-";
        const int KeepPrBackups = 10;

        static PrMerge()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        static HttpWebRequest CreateRequest(string url, string accept = "application/vnd.github+json")
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Ignition-launcher";
            req.Accept = accept;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 30000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return req;
        }

        static string GetString(string url, string accept = "application/vnd.github+json")
        {
            var req = CreateRequest(url, accept);
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return rd.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r)
            {
                using (r)
                {
                    if ((int)r.StatusCode == 403 || (int)r.StatusCode == 429)
                    {
                        string when = "";
                        if (r.Headers["X-RateLimit-Remaining"] == "0" && long.TryParse(r.Headers["X-RateLimit-Reset"], out long reset))
                            when = " " + L.F("Try again after {0}.", DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime().ToString("t", L.Culture));
                        throw new IOException(L.T("GitHub's check limit for your internet address is used up for now.") + when, ex);
                    }
                    throw new IOException($"GitHub returned {(int)r.StatusCode} ({r.StatusDescription}).", ex);
                }
            }
        }

        internal static IEnumerable<Dictionary<string, object>> ReadPages(string url, int perPage, Func<string, string> fetch = null)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            if (fetch == null) fetch = address => GetString(address);
            for (int page = 1; ; page++)
            {
                var items = ser.Deserialize<object[]>(fetch($"{url}&per_page={perPage}&page={page}"));
                if (items == null) throw new IOException("GitHub returned an invalid list response.");
                foreach (var item in items) yield return (Dictionary<string, object>)item;
                if (items.Length < perPage) yield break;
            }
        }

        // Isolate automatic restore and retention by repository AND target folder.
        internal static string BackupDirectory(Package pkg, string repo, string targetDir)
        {
            string key = RequireRepo(repo).ToLowerInvariant() + "\n" +
                Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Path.Combine(pkg.Root, "backups", "pr-merges",
                    BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant());
        }

        public static List<LarpPrSummary> FetchOpenPrs(string repo, int perPage = 100)
        {
            repo = RequireRepo(repo);
            if (perPage < 1 || perPage > 100) throw new ArgumentOutOfRangeException(nameof(perPage));
            var list = new List<LarpPrSummary>();
            foreach (var o in ReadPages($"https://api.github.com/repos/{repo}/pulls?state=open&sort=updated&direction=desc", perPage))
            {
                var pr = new LarpPrSummary
                {
                    Number = o.TryGetValue("number", out var num) ? Convert.ToInt32(num) : 0,
                    Title = o.TryGetValue("title", out var t) ? t as string ?? "" : "",
                    State = o.TryGetValue("state", out var st) ? st as string ?? "open" : "open",
                    HtmlUrl = o.TryGetValue("html_url", out var hu) ? hu as string ?? "" : "",
                    Body = o.TryGetValue("body", out var bd) ? bd as string ?? "" : "",
                };
                if (o.TryGetValue("user", out var uo) && uo is Dictionary<string, object> ud && ud.TryGetValue("login", out var lg))
                    pr.Author = lg as string ?? "";
                if (o.TryGetValue("updated_at", out var ua) && ua is string uas &&
                    DateTime.TryParse(uas, null, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                    pr.UpdatedAt = dt.ToLocalTime();
                if (o.TryGetValue("labels", out var la) && la is object[] larr)
                    foreach (var lo in larr.OfType<Dictionary<string, object>>())
                        if (lo.TryGetValue("name", out var ln) && ln is string lns && lns.Length > 0)
                            pr.Labels.Add(lns);
                if (pr.Number > 0) list.Add(pr);
            }
            return list;
        }

        public static (LarpPrSummary Summary, List<LarpPrFile> Files) InspectPr(int prNumber, string repo)
        {
            repo = RequireRepo(repo);
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            string prJson = GetString($"https://api.github.com/repos/{repo}/pulls/{prNumber}");
            var po = ser.Deserialize<Dictionary<string, object>>(prJson);
            var summary = new LarpPrSummary
            {
                Number = po.TryGetValue("number", out var num) ? Convert.ToInt32(num) : prNumber,
                Title = po.TryGetValue("title", out var t) ? t as string ?? "" : "",
                State = po.TryGetValue("state", out var st) ? st as string ?? "open" : "open",
                HtmlUrl = po.TryGetValue("html_url", out var hu) ? hu as string ?? "" : "",
                Body = po.TryGetValue("body", out var bd) ? bd as string ?? "" : "",
            };
            if (po.TryGetValue("user", out var uo) && uo is Dictionary<string, object> ud && ud.TryGetValue("login", out var lg))
                summary.Author = lg as string ?? "";

            var files = new List<LarpPrFile>();
            foreach (var fo in ReadPages($"https://api.github.com/repos/{repo}/pulls/{prNumber}/files?", 100))
            {
                files.Add(new LarpPrFile
                {
                    Filename = fo.TryGetValue("filename", out var fn) ? fn as string ?? "" : "",
                    Status = fo.TryGetValue("status", out var fs) ? fs as string ?? "" : "",
                    Additions = fo.TryGetValue("additions", out var ad) ? Convert.ToInt32(ad) : 0,
                    Deletions = fo.TryGetValue("deletions", out var dl) ? Convert.ToInt32(dl) : 0,
                    Patch = fo.TryGetValue("patch", out var pt) ? pt as string ?? "" : "",
                });
            }
            // GitHub caps this endpoint at 3,000 files. Never merge an incomplete inspection.
            if (po.TryGetValue("changed_files", out var changed) && Convert.ToInt32(changed) != files.Count)
                throw new IOException("GitHub did not return every changed file. This PR cannot be safely inspected or merged.");
            return (summary, files);
        }

        public static string DownloadPatch(int prNumber, string repo) =>
            GetString($"https://patch-diff.githubusercontent.com/raw/{RequireRepo(repo)}/pull/{prNumber}.patch", "text/plain");

        public static List<FileInfo> ListBackups(Package pkg, string repo, string targetDir)
        {
            try
            {
                var d = new DirectoryInfo(BackupDirectory(pkg, repo, targetDir));
                return d.Exists
                    ? d.GetFiles(BackupPrefix + "*.zip").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList()
                    : new List<FileInfo>();
            }
            catch { return new List<FileInfo>(); }
        }

        public static string CreateBackup(Package pkg, int prNumber, string targetDir, string repo)
        {
            string backupDir = BackupDirectory(pkg, repo, targetDir);
            Directory.CreateDirectory(backupDir);
            string zipPath = Path.Combine(backupDir, $"{BackupPrefix}{prNumber}-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");

            var skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "backups", "cache", "data", "logs", ".git", "target", ".update", ".update-old"
            };

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (string file in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(targetDir.TrimEnd('\\').Length + 1);
                    string top = rel.Split('\\', '/')[0];
                    if (skipDirs.Contains(top)) continue;
                    archive.CreateEntryFromFile(file, rel.Replace('\\', '/'), CompressionLevel.Fastest);
                }
            }

            foreach (var old in ListBackups(pkg, repo, targetDir).Skip(KeepPrBackups))
                try { old.Delete(); } catch { }

            return zipPath;
        }

        public static void RestoreBackup(string backupZip, string targetDir)
        {
            if (!File.Exists(backupZip))
                throw new FileNotFoundException(L.T("Backup file not found."), backupZip);

            using (var archive = ZipFile.OpenRead(backupZip))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) continue;
                    string dest = Path.GetFullPath(Path.Combine(targetDir, entry.FullName.Replace('/', '\\')));
                    if (!dest.StartsWith(Path.GetFullPath(targetDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, overwrite: true);
                }
            }
        }

        public static HashSet<int> GetMergedPrNumbers(string targetDir, string repo)
        {
            var set = new HashSet<int>();
            try
            {
                string manifest = Path.Combine(targetDir, "ignition-merged-prs.json");
                if (!File.Exists(manifest)) return set;
                var ser = new JavaScriptSerializer();
                var arr = ser.Deserialize<object[]>(File.ReadAllText(manifest, Encoding.UTF8));
                if (arr == null) return set;
                foreach (var item in arr.OfType<Dictionary<string, object>>())
                    if (string.Equals(item.TryGetValue("repo", out var source) ? source as string : LegacyPrRepo,
                                      repo, StringComparison.OrdinalIgnoreCase) && item.TryGetValue("pr", out var p))
                        set.Add(Convert.ToInt32(p));
            }
            catch { }
            return set;
        }

        public static PrMergeOutcome BackupAndMerge(
            Package pkg,
            int prNumber,
            string targetDir,
            string repo,
            Action<string> progress = null)
        {
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
                return new PrMergeOutcome { Success = false, Message = L.T("Target folder does not exist.") };

            progress?.Invoke(L.F("Inspecting PR #{0}…", prNumber));
            var (summary, files) = InspectPr(prNumber, repo);
            if (files.Count == 0)
                return new PrMergeOutcome { Success = false, Message = L.F("PR #{0} has no file changes.", prNumber) };

            bool needsCargo = files.Any(f => f.IsRustSource);
            bool hasGitRepo = Directory.Exists(Path.Combine(targetDir, ".git")) || File.Exists(Path.Combine(targetDir, ".git"));
            bool useGit = hasGitRepo && IsGitAvailable();
            if (hasGitRepo && !useGit)
                return new PrMergeOutcome { Message = L.T("This target is a source checkout, but Git is unavailable to Ignition. Install Git in the same Windows/Wine environment before applying a PR.") };
            if (!useGit && (repo.Equals(Darner.Repo, StringComparison.OrdinalIgnoreCase) ||
                           files.Any(f => !f.IsRuntimeAsset || f.IsRustSource || f.Status == "renamed")))
                return new PrMergeOutcome { Message = L.F("This PR needs a source checkout of {0} and Git. The installed-file patcher only supports runtime assets in larp-compatible layouts.", repo) };

            progress?.Invoke(L.T("Creating pre-merge backup…"));
            string backupZip = CreateBackup(pkg, prNumber, targetDir, repo);

            progress?.Invoke(L.F("Downloading patch for PR #{0}…", prNumber));
            string patchText = DownloadPatch(prNumber, repo);
            string tempPatch = Path.Combine(Path.GetTempPath(), $"ignition-pr-{prNumber}-{Guid.NewGuid():N}.patch");
            File.WriteAllText(tempPatch, patchText, new UTF8Encoding(false));

            try
            {
                if (useGit)
                {
                    progress?.Invoke(L.T("Checking patch cleanly with git apply --check…"));
                    var check = RunTool("git", $"apply --check \"{tempPatch}\"", targetDir);
                    if (check.ExitCode != 0)
                    {
                        return new PrMergeOutcome
                        {
                            Success = false,
                            BackupZip = backupZip,
                            NeedsCargoBuild = needsCargo,
                            Message = L.T("Merge conflict detected (no files were modified):") + "\n" + check.StdErr.Trim()
                        };
                    }

                    progress?.Invoke(L.F("Merging PR #{0}…", prNumber));
                    var apply = RunTool("git", $"apply \"{tempPatch}\"", targetDir);
                    if (apply.ExitCode != 0)
                    {
                        RestoreBackup(backupZip, targetDir);
                        return new PrMergeOutcome
                        {
                            Success = false,
                            BackupZip = backupZip,
                            NeedsCargoBuild = needsCargo,
                            Message = L.T("Merge failed and was rolled back from backup:") + "\n" + apply.StdErr.Trim()
                        };
                    }
                }
                else
                {
                    // Non-git Ignition package directory: apply runtime/shader hunks cleanly with exact context checks
                    progress?.Invoke(L.T("Applying runtime/shader patch hunks…"));
                    try
                    {
                        ApplyRuntimeFilesFromGitHub(targetDir, files);
                    }
                    catch (Exception ex)
                    {
                        RestoreBackup(backupZip, targetDir);
                        return new PrMergeOutcome
                        {
                            Success = false,
                            BackupZip = backupZip,
                            NeedsCargoBuild = needsCargo,
                            Message = L.T("Patch failed and was rolled back from backup:") + " " + ex.Message
                        };
                    }
                }

                RecordMergedPr(targetDir, repo, prNumber, summary.Title, backupZip, files);

                return new PrMergeOutcome
                {
                    Success = true,
                    BackupZip = backupZip,
                    NeedsCargoBuild = needsCargo,
                    Message = needsCargo
                        ? L.F("PR #{0} merged cleanly. Rust source files changed; follow the selected repository's build instructions before running the updated program.", prNumber)
                        : L.F("PR #{0} merged cleanly. Backup saved to {1}.", prNumber, backupZip)
                };
            }
            finally
            {
                try { if (File.Exists(tempPatch)) File.Delete(tempPatch); } catch { }
            }
        }

        static void ApplyRuntimeFilesFromGitHub(string targetDir, List<LarpPrFile> files)
        {
            foreach (var f in files)
            {
                string mappedRel = MapRepoPathToIgnition(targetDir, f.Filename);
                string fullPath = Path.GetFullPath(Path.Combine(targetDir, mappedRel));
                if (!fullPath.StartsWith(Path.GetFullPath(targetDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid path in PR: " + f.Filename);

                if (string.Equals(f.Status, "removed", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(fullPath)) File.Delete(fullPath);
                    continue;
                }

                if (string.IsNullOrEmpty(f.Patch))
                    throw new InvalidOperationException("Binary or empty patch cannot be applied without git: " + f.Filename);

                string existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : "";
                string updated = ApplyUnifiedPatchText(existing, f.Patch, f.Filename);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllText(fullPath, updated, new UTF8Encoding(false));
            }
        }

        static string MapRepoPathToIgnition(string targetDir, string repoPath)
        {
            string norm = repoPath.Replace('/', '\\');
            // In Ignition's tidied folder layout, shader-replace\ lives inside bin\shader-replace\
            if (norm.StartsWith("shader-replace\\", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(Path.Combine(targetDir, "bin")))
            {
                return Path.Combine("bin", norm);
            }
            return norm;
        }

        static string ApplyUnifiedPatchText(string originalText, string patch, string filename)
        {
            string lineEnding = originalText.Contains("\r\n") ? "\r\n" : "\n";
            var lines = originalText.Length == 0
                ? new List<string>()
                : originalText.Replace("\r\n", "\n").Split('\n').ToList();

            var patchLines = patch.Replace("\r\n", "\n").Split('\n');
            var hunkHeader = new Regex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
            int offset = 0;
            int i = 0;

            while (i < patchLines.Length)
            {
                var m = hunkHeader.Match(patchLines[i]);
                if (!m.Success) { i++; continue; }

                int oldStart = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                i++;

                var expectedOld = new List<string>();
                var newChunk = new List<string>();
                while (i < patchLines.Length && !patchLines[i].StartsWith("@@ "))
                {
                    string pl = patchLines[i];
                    if (pl.StartsWith("\\ No newline")) { i++; continue; }
                    if (pl.Length == 0) { i++; continue; }
                    char tag = pl[0];
                    string content = pl.Substring(1);
                    if (tag == ' ')
                    {
                        expectedOld.Add(content);
                        newChunk.Add(content);
                    }
                    else if (tag == '-')
                    {
                        expectedOld.Add(content);
                    }
                    else if (tag == '+')
                    {
                        newChunk.Add(content);
                    }
                    i++;
                }

                int at = Math.Max(0, oldStart - 1 + offset);
                if (at + expectedOld.Count > lines.Count)
                    throw new InvalidOperationException($"Hunk out of bounds in {filename}.");

                for (int k = 0; k < expectedOld.Count; k++)
                {
                    if (lines[at + k] != expectedOld[k])
                        throw new InvalidOperationException($"Context mismatch in {filename} at line {at + k + 1}.");
                }

                lines.RemoveRange(at, expectedOld.Count);
                lines.InsertRange(at, newChunk);
                offset += newChunk.Count - expectedOld.Count;
            }

            return string.Join(lineEnding, lines);
        }

        static void RecordMergedPr(string targetDir, string repo, int prNumber, string title, string backupZip, List<LarpPrFile> files)
        {
            string manifestPath = Path.Combine(targetDir, "ignition-merged-prs.json");
            var ser = new JavaScriptSerializer();
            var list = new List<object>();
            if (File.Exists(manifestPath))
            {
                try
                {
                    var existing = ser.Deserialize<object[]>(File.ReadAllText(manifestPath, Encoding.UTF8));
                    if (existing != null) list.AddRange(existing);
                }
                catch { }
            }

            list.Add(new Dictionary<string, object>
            {
                ["repo"] = RequireRepo(repo),
                ["pr"] = prNumber,
                ["title"] = title,
                ["mergedAtUtc"] = DateTime.UtcNow.ToString("o"),
                ["backupZip"] = Path.GetFileName(backupZip),
                ["files"] = files.Select(f => f.Filename).ToArray()
            });

            File.WriteAllText(manifestPath, ser.Serialize(list), Encoding.UTF8);
        }

        static bool IsGitAvailable()
        {
            try
            {
                var r = RunTool("git", "--version", Environment.CurrentDirectory);
                return r.ExitCode == 0;
            }
            catch { return false; }
        }

        static (int ExitCode, string StdOut, string StdErr) RunTool(string exe, string args, string workDir)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                return (p.ExitCode, stdout, stderr);
            }
        }
    }
}