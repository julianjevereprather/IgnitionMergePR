// Offline backend checks; compiles the actual PrMerge.cs with minimal application stubs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Ignition
{
    static class GitHub { public const string LarpCityRepo = "larpcity/larp"; }
    static class Darner { public const string Repo = "tyr0nsur/Darner"; }
    sealed class Package { public string Root; }
    static class L
    {
        public static CultureInfo Culture => CultureInfo.InvariantCulture;
        public static string T(string s) => s;
        public static string F(string s, params object[] args) => string.Format(s, args);
    }
    static class Regression
    {
        static readonly List<string> Results = new List<string>();
        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            Results.Add("PASS: " + name);
        }
        static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "ignition-pr-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                foreach (var repo in new[] { "gamingwithhomie/larp", "larpcity/larp", "DelusionalWizard/DelusionFix",
                    "RicerBoy/DropItLikeItsHot", "tyr0nsur/Darner", "my-user/custom_fork", "owner/.github" })
                    Check(PrMerge.RequireRepo(" " + repo + " ") == repo, "repository: " + repo);
                foreach (var invalid in new[] { "", "owner", "owner/repo?x=1", "../repo", "owner/..", "owner/repo/extra" })
                {
                    bool rejected = false;
                    try { PrMerge.RequireRepo(invalid); } catch (ArgumentException) { rejected = true; }
                    Check(rejected, "reject invalid repository: " + invalid);
                }

                var calls = new List<string>();
                var pages = PrMerge.ReadPages("https://api.github.com/repos/me/fork/pulls?state=open", 2, url =>
                {
                    calls.Add(url);
                    return calls.Count == 1 ? "[{\"number\":1},{\"number\":2}]" : "[{\"number\":3}]";
                }).ToList();
                Check(pages.Count == 3 && calls.Count == 2 && calls[1].EndsWith("&per_page=2&page=2"), "pagination includes later page");
                Check(calls.All(u => u.Contains("repos/me/fork/pulls?")), "pagination preserves repository");
                Check(!PrMerge.ReadPages("https://example.invalid?", 100, _ => "[]").Any(), "empty repository");
                int requests = 0;
                Check(PrMerge.ReadPages("https://example.invalid?", 1, _ => ++requests == 1 ? "[{}]" : "[]").Count() == 1 && requests == 2,
                    "exact page boundary fetches final empty page");

                File.WriteAllText(Path.Combine(root, "ignition-merged-prs.json"),
                    "[{\"pr\":1},{\"repo\":\"me/fork\",\"pr\":2},{\"repo\":\"other/fork\",\"pr\":1}]");
                Check(PrMerge.GetMergedPrNumbers(root, "larpcity/larp").SetEquals(new[] { 1 }), "legacy history belongs to LarpCity");
                Check(PrMerge.GetMergedPrNumbers(root, "ME/FORK").SetEquals(new[] { 2 }), "history is repository scoped and case insensitive");
                Check(PrMerge.GetMergedPrNumbers(root, "new/fork").Count == 0, "unrelated repository has no merged PRs");
                var pkg = new Package { Root = root };
                string first = PrMerge.BackupDirectory(pkg, "me/fork", root);
                Check(first != PrMerge.BackupDirectory(pkg, "other/fork", root), "backup repository isolation");
                Check(first != PrMerge.BackupDirectory(pkg, "me/fork", Path.Combine(root, "other")), "backup target isolation");
                Check(first == PrMerge.BackupDirectory(pkg, "ME/FORK", root + Path.DirectorySeparatorChar), "backup identity normalization");
                Directory.CreateDirectory(first);
                string backup = Path.Combine(first, "larp-pr-1-test.zip");
                File.WriteAllBytes(backup, new byte[0]); // Listing only: no extraction.
                Check(PrMerge.ListBackups(pkg, "me/fork", root).Count == 1, "backup discovery");
                Check(PrMerge.ListBackups(pkg, "other/fork", root).Count == 0, "restore cannot select another repository backup");
                Results.Add("All offline checks passed. Live API and UI checks are separate.");
                return 0;
            }
            catch (Exception ex) { Results.Add(ex.ToString()); return 1; }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
                string report = string.Join(Environment.NewLine, Results);
                Console.WriteLine(report);
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-results.txt"), report);
            }
        }
    }
}
