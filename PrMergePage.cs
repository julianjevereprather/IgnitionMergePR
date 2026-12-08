// The PRs tab: review open pull requests from the selected repository, inspect every file and diff they modify,
// and cleanly merge them with an automatic ZIP backup and one-click restore.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Ignition
{
    sealed class PrMergePage : Control
    {
        readonly Package pkg;
        readonly Action<string> log;
        readonly Func<bool> gameRunning;
        readonly Func<string> getRepository;
        string repository;
        int inspectionVersion;
        bool inspected;

        readonly Label statusLabel, targetLabel, inspectHeader, diffHeader;
        readonly TextBox searchBox, targetBox;
        readonly PillButton refreshBtn, browseTargetBtn, mergeBtn, restoreBtn, openGitHubBtn;
        readonly ListBox prList, fileList;
        readonly RichTextBox diffBox;

        List<LarpPrSummary> allPrs = new List<LarpPrSummary>();
        List<LarpPrSummary> filteredPrs = new List<LarpPrSummary>();
        List<LarpPrFile> currentFiles = new List<LarpPrFile>();
        LarpPrSummary selectedPr;
        HashSet<int> mergedPrs = new HashSet<int>();
        bool busy;

        int S(float v) => (int)Math.Round(v * DeviceDpi / 96f * Theme.Zoom);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        public PrMergePage(Package pkg, Action<string> log, Func<bool> gameRunning, Func<string> getRepository)
        {
            this.pkg = pkg;
            this.log = log;
            this.gameRunning = gameRunning;
            this.getRepository = getRepository ?? throw new ArgumentNullException(nameof(getRepository));
            repository = PrMerge.RequireRepo(getRepository());

            BackColor = Theme.Dialog;
            ForeColor = Theme.DialogText;
            Font = Theme.Z(Theme.Body);
            DoubleBuffered = true;

            statusLabel = new Label
            {
                AutoSize = true,
                ForeColor = Theme.DialogText,
                Font = Theme.Z(Theme.BodyBold),
                Text = L.F("Pull requests from {0}", repository),
                UseMnemonic = false
            };

            targetLabel = new Label
            {
                AutoSize = true,
                ForeColor = Theme.Muted,
                Font = Theme.Z(Theme.Small),
                Text = L.T("Target folder (installed files or source checkout):"),
                UseMnemonic = false
            };

            targetBox = new TextBox
            {
                BackColor = Theme.Field,
                ForeColor = Theme.FieldText,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Z(Theme.Small),
                Text = (pkg.IsDarner ? pkg.DarnerDir : pkg.Root) ?? ""
            };

            browseTargetBtn = new PillButton(L.T("Folder…"), false, 9f);
            browseTargetBtn.Click += (s, e) => BrowseTargetFolder();

            searchBox = new TextBox
            {
                BackColor = Theme.Field,
                ForeColor = Theme.FieldText,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Z(Theme.Body),
            };
            searchBox.TextChanged += (s, e) => ApplyFilter();

            refreshBtn = new PillButton(L.T("Refresh"), false, 9.5f);
            refreshBtn.Click += (s, e) => ReloadPrs();

            mergeBtn = new PillButton(L.T("Backup & Merge PR"), true, 9.5f) { Enabled = false };
            mergeBtn.Click += (s, e) => MergeSelectedPr();

            restoreBtn = new PillButton(L.T("Restore backup…"), false, 9.5f);
            restoreBtn.Click += (s, e) => RestoreFromBackup();

            openGitHubBtn = new PillButton(L.T("Open on GitHub"), false, 9.5f) { Enabled = false };
            openGitHubBtn.Click += (s, e) =>
            {
                if (selectedPr != null && !string.IsNullOrEmpty(selectedPr.HtmlUrl))
                    try { Process.Start(new ProcessStartInfo(selectedPr.HtmlUrl) { UseShellExecute = true }); } catch { }
            };

            prList = new ListBox
            {
                BackColor = Theme.Field,
                ForeColor = Theme.FieldText,
                BorderStyle = BorderStyle.FixedSingle,
                IntegralHeight = false,
                Font = Theme.Z(Theme.Small),
            };
            prList.HandleCreated += (s, e) => { try { SetWindowTheme(prList.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };
            prList.SelectedIndexChanged += (s, e) => OnPrSelected();

            inspectHeader = new Label
            {
                AutoSize = true,
                ForeColor = Theme.DialogText,
                Font = Theme.Z(Theme.BodyBold),
                Text = L.T("Select a pull request on the left to inspect its edited files."),
                UseMnemonic = false
            };

            fileList = new ListBox
            {
                BackColor = Theme.Field,
                ForeColor = Theme.FieldText,
                BorderStyle = BorderStyle.FixedSingle,
                IntegralHeight = false,
                Font = Theme.Z(Theme.Small),
            };
            fileList.HandleCreated += (s, e) => { try { SetWindowTheme(fileList.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };
            fileList.SelectedIndexChanged += (s, e) => OnFileSelected();

            diffHeader = new Label
            {
                AutoSize = true,
                ForeColor = Theme.Muted,
                Font = Theme.Z(Theme.Small),
                Text = L.T("Unified diff preview"),
                UseMnemonic = false
            };

            diffBox = new RichTextBox
            {
                BackColor = Theme.LogBack,
                ForeColor = Theme.LogText,
                BorderStyle = BorderStyle.FixedSingle,
                ReadOnly = true,
                WordWrap = false,
                Font = new Font("Consolas", 9f * Theme.Zoom),
            };
            diffBox.HandleCreated += (s, e) => { try { SetWindowTheme(diffBox.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { } };

            Controls.AddRange(new Control[]
            {
                statusLabel, targetLabel, targetBox, browseTargetBtn,
                searchBox, refreshBtn, mergeBtn, restoreBtn, openGitHubBtn,
                prList, inspectHeader, fileList, diffHeader, diffBox
            });

            targetBox.TextChanged += (s, e) => { RefreshMergedSet(); ApplyFilter(); };
            Resize += (s, e) => Arrange();
            Paint += (s, e) => { using (var b = new SolidBrush(Theme.Dialog)) e.Graphics.FillRectangle(b, ClientRectangle); };
        }

        public void Opened()
        {
            RefreshMergedSet();
            if ((!SameRepository() || allPrs.Count == 0) && !busy)
                ReloadPrs();
        }

        void RefreshMergedSet()
        {
            string dir = targetBox.Text.Trim();
            mergedPrs = Directory.Exists(dir) ? PrMerge.GetMergedPrNumbers(dir, repository) : new HashSet<int>();
        }

        void Arrange()
        {
            int pad = S(6);
            int top = pad;
            int w = Math.Max(S(300), ClientSize.Width - pad * 2);

            statusLabel.Location = new Point(pad, top);
            top += statusLabel.PreferredHeight + S(8);

            // Target directory row
            targetLabel.Location = new Point(pad, top + S(5));
            int btnW = S(104), btnH = S(30);
            browseTargetBtn.Bounds = new Rectangle(pad + w - btnW, top, btnW, btnH);
            int tx = targetLabel.Right + S(8);
            targetBox.Bounds = new Rectangle(tx, top + S(3), Math.Max(S(120), browseTargetBtn.Left - tx - S(8)), S(24));
            top += btnH + S(10);

            // Action toolbar row
            int toolH = S(34);
            int rightX = pad + w;
            foreach (var b in new[] { openGitHubBtn, restoreBtn, mergeBtn, refreshBtn })
            {
                int bw = Math.Max(S(128), TextRenderer.MeasureText(b.Text, Theme.Z(Theme.BodyBold)).Width + S(32));
                rightX -= bw;
                b.Bounds = new Rectangle(rightX, top, bw, toolH);
                rightX -= S(10);
            }
            searchBox.Bounds = new Rectangle(pad, top + S(5), Math.Max(S(160), rightX - pad - S(6)), S(24));
            top += toolH + S(12);

            // Split pane: left PR list (36%), right file list + diff preview (64%)
            int bodyH = Math.Max(S(160), ClientSize.Height - top - pad);
            int leftW = Math.Max(S(240), (int)(w * 0.36f));
            int gap = S(14);
            int rightLeft = pad + leftW + gap;
            int rightW = Math.Max(S(240), w - leftW - gap);

            prList.Bounds = new Rectangle(pad, top, leftW, bodyH);

            int ry = top;
            inspectHeader.MaximumSize = new Size(rightW, 0);
            inspectHeader.Location = new Point(rightLeft, ry);
            ry += inspectHeader.PreferredHeight + S(8);

            int filesH = Math.Min(S(155), Math.Max(S(90), (bodyH - S(50)) / 3));
            fileList.Bounds = new Rectangle(rightLeft, ry, rightW, filesH);
            ry += filesH + S(8);

            diffHeader.Location = new Point(rightLeft, ry);
            ry += diffHeader.PreferredHeight + S(4);

            diffBox.Bounds = new Rectangle(rightLeft, ry, rightW, Math.Max(S(60), top + bodyH - ry));
        }

        void BrowseTargetFolder()
        {
            using (var dlg = new FolderBrowserDialog { SelectedPath = targetBox.Text.Trim(), Description = L.T("Select the installed folder or a source checkout of the selected repository") })
            {
                if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    targetBox.Text = dlg.SelectedPath;
                    RefreshMergedSet();
                    ApplyFilter();
                }
            }
        }

        bool SameRepository() => string.Equals(repository, getRepository(), StringComparison.OrdinalIgnoreCase);

        void ClearInspection()
        {
            inspectionVersion++;
            inspected = false;
            selectedPr = null;
            currentFiles.Clear();
            fileList.Items.Clear();
            diffBox.Clear();
            mergeBtn.Enabled = openGitHubBtn.Enabled = false;
            inspectHeader.Text = L.T("Select a pull request on the left to inspect its edited files.");
            diffHeader.Text = L.T("Unified diff preview");
        }

        void SetBusy(bool value)
        {
            busy = value;
            refreshBtn.Enabled = restoreBtn.Enabled = browseTargetBtn.Enabled = targetBox.Enabled = !value;
            prList.Enabled = searchBox.Enabled = !value;
            mergeBtn.Enabled = !value && inspected && selectedPr != null;
        }

        async void ReloadPrs()
        {
            if (busy || IsDisposed) return;
            repository = PrMerge.RequireRepo(getRepository());
            string repo = repository;
            ClearInspection();
            allPrs.Clear();
            ApplyFilter();
            SetBusy(true);
            statusLabel.Text = L.F("Loading open PRs from {0}…", repo);
            try
            {
                var result = await Task.Run(() => PrMerge.FetchOpenPrs(repo));
                if (IsDisposed || !SameRepository()) return;
                allPrs = result;
                RefreshMergedSet();
                statusLabel.Text = L.F("Showing {0} open pull requests from {1}", allPrs.Count, repo);
                ApplyFilter();
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                statusLabel.Text = L.T("Couldn't load PRs:") + " " + ex.Message;
                log?.Invoke("pr fetch " + repo + ": " + ex.Message);
            }
            finally
            {
                if (!IsDisposed)
                {
                    SetBusy(false);
                    if (!SameRepository()) ReloadPrs();
                }
            }
        }

        void ApplyFilter()
        {
            string q = searchBox.Text.Trim().TrimStart('#');
            filteredPrs = string.IsNullOrEmpty(q)
                ? allPrs.ToList()
                : allPrs.Where(p =>
                    p.Number.ToString().Contains(q) ||
                    p.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.Author.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.Labels.Any(l => l.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

            prList.BeginUpdate();
            prList.Items.Clear();
            foreach (var p in filteredPrs)
            {
                string tag = mergedPrs.Contains(p.Number) ? "[MERGED] " : "";
                string lbl = p.Labels.Count > 0 ? $" [{string.Join(", ", p.Labels.Take(2))}]" : "";
                prList.Items.Add($"{tag}#{p.Number}  {p.Title}  (@{p.Author}){lbl}");
            }
            prList.EndUpdate();
        }

        async void OnPrSelected()
        {
            int idx = prList.SelectedIndex;
            if (idx < 0 || idx >= filteredPrs.Count)
            {
                ClearInspection();
                return;
            }

            ClearInspection();
            selectedPr = filteredPrs[idx];
            openGitHubBtn.Enabled = true;
            mergeBtn.Enabled = false;
            fileList.Items.Clear();
            diffBox.Clear();
            inspectHeader.Text = L.F("Inspecting PR #{0}: {1}…", selectedPr.Number, selectedPr.Title);
            Arrange();

            int prNum = selectedPr.Number;
            string repo = repository;
            int version = inspectionVersion;
            try
            {
                var result = await Task.Run(() => PrMerge.InspectPr(prNum, repo));
                if (IsDisposed || version != inspectionVersion || !SameRepository() || selectedPr == null || selectedPr.Number != prNum) return;
                currentFiles = result.Files;
                inspected = true;
                mergeBtn.Enabled = !busy;
                int adds = currentFiles.Sum(f => f.Additions);
                int dels = currentFiles.Sum(f => f.Deletions);
                bool rust = currentFiles.Any(f => f.IsRustSource);
                string kind = rust ? L.T("Rust source change (requires cargo build)") : L.T("Review the files before applying this PR");

                inspectHeader.Text = $"#{prNum} · {currentFiles.Count} files (+{adds} / -{dels}) · {kind}";
                fileList.BeginUpdate();
                fileList.Items.Clear();
                foreach (var f in currentFiles)
                {
                    string mark = f.Status == "added" ? "[A]" : f.Status == "removed" ? "[D]" : "[M]";
                    fileList.Items.Add($"{mark} {f.Filename}   (+{f.Additions} / -{f.Deletions})");
                }
                fileList.EndUpdate();
                Arrange();
                if (fileList.Items.Count > 0) fileList.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                if (IsDisposed || version != inspectionVersion || !SameRepository()) return;
                inspectHeader.Text = L.T("Couldn't inspect PR:") + " " + ex.Message;
                Arrange();
            }
        }

        void OnFileSelected()
        {
            int idx = fileList.SelectedIndex;
            if (idx < 0 || idx >= currentFiles.Count) return;
            var f = currentFiles[idx];
            diffHeader.Text = $"{f.Filename} ({f.Status}, +{f.Additions} / -{f.Deletions})";
            RenderColoredDiff(string.IsNullOrEmpty(f.Patch) ? L.T("(No text diff available for this file)") : f.Patch);
        }

        void RenderColoredDiff(string patch)
        {
            diffBox.Clear();
            foreach (string line in patch.Replace("\r\n", "\n").Split('\n'))
            {
                Color c = Theme.LogText;
                if (line.StartsWith("@@")) c = Theme.Accent;
                else if (line.StartsWith("+")) c = Color.FromArgb(120, 225, 145);
                else if (line.StartsWith("-")) c = Color.FromArgb(245, 115, 115);
                diffBox.SelectionStart = diffBox.TextLength;
                diffBox.SelectionLength = 0;
                diffBox.SelectionColor = c;
                diffBox.AppendText(line + Environment.NewLine);
            }
            diffBox.SelectionStart = 0;
            diffBox.ScrollToCaret();
        }

        async void MergeSelectedPr()
        {
            if (busy || selectedPr == null || !inspected) return;
            if (!SameRepository()) { ReloadPrs(); return; }
            if (gameRunning != null && gameRunning())
            {
                Dialog.Show(FindForm(), L.T("Game is running"), L.T("Close the game before merging a PR."), new[] { L.T("OK") });
                return;
            }

            string targetDir = targetBox.Text.Trim();
            int prNum = selectedPr.Number;
            string title = selectedPr.Title;
            string repo = repository;
            string fileSummary = string.Join("\n", currentFiles.Take(12).Select(f => $"  • {f.Filename} (+{f.Additions}/-{f.Deletions})"));
            if (currentFiles.Count > 12) fileSummary += $"\n  … +{currentFiles.Count - 12} more files";

            int choice = Dialog.Show(
                FindForm(),
                L.F("Merge {0} PR #{1}?", repo, prNum),
                L.F("Ignition will back up your target folder into backups\\ first, then cleanly merge PR #{0}:\n{1}\n\nAffected files ({2}):\n{3}",
                    prNum, title, currentFiles.Count, fileSummary),
                new[] { L.T("Cancel"), L.T("Backup & Merge") },
                primary: 1,
                cancel: 0);

            if (choice != 1) return;

            if (!SameRepository()) { ReloadPrs(); return; }
            SetBusy(true);

            var progress = new Progress<string>(msg => { if (!IsDisposed) statusLabel.Text = msg; });
            try
            {
                var res = await Task.Run(() => PrMerge.BackupAndMerge(pkg, prNum, targetDir, repo,
                    msg => ((IProgress<string>)progress).Report(msg)));
                if (IsDisposed) return;
                statusLabel.Text = res.Message;
                log?.Invoke($"{repo} pr #{prNum}: {res.Message}");
                RefreshMergedSet();
                ApplyFilter();
                Dialog.Show(FindForm(), res.Success ? L.T("PR Merged") : L.T("Merge Aborted"), res.Message, new[] { L.T("OK") });
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                statusLabel.Text = L.T("Merge error:") + " " + ex.Message;
                log?.Invoke($"{repo} pr #{prNum} merge error: {ex.Message}");
                Dialog.Show(FindForm(), L.T("Merge failed"), ex.Message, new[] { L.T("OK") });
            }
            finally
            {
                if (!IsDisposed)
                {
                    SetBusy(false);
                    if (!SameRepository()) ReloadPrs();
                }
            }
        }

        void RestoreFromBackup()
        {
            if (busy) return;
            if (!SameRepository()) { ReloadPrs(); return; }
            if (gameRunning != null && gameRunning())
            {
                Dialog.Show(FindForm(), L.T("Game is running"), L.T("Close the game before restoring a backup."), new[] { L.T("OK") });
                return;
            }
            var backups = PrMerge.ListBackups(pkg, repository, targetBox.Text.Trim());
            if (backups.Count == 0)
            {
                Dialog.Show(FindForm(), L.T("No PR backups"), L.T("No PR backups were found for this repository and target folder."), new[] { L.T("OK") });
                return;
            }

            var latest = backups[0];
            int choice = Dialog.Show(
                FindForm(),
                L.T("Restore latest PR backup?"),
                L.F("Restore {0} into:\n{1}\n\nThis overwrites merged PR changes with the pre-merge snapshot.", latest.Name, targetBox.Text.Trim()),
                new[] { L.T("Cancel"), L.T("Restore backup") },
                primary: 1,
                cancel: 0);

            if (choice != 1) return;

            try
            {
                PrMerge.RestoreBackup(latest.FullName, targetBox.Text.Trim());
                RefreshMergedSet();
                ApplyFilter();
                statusLabel.Text = L.F("Restored {0}.", latest.Name);
                log?.Invoke("pr restore: " + latest.Name);
            }
            catch (Exception ex)
            {
                Dialog.Show(FindForm(), L.T("Restore failed"), ex.Message, new[] { L.T("OK") });
            }
        }
    }
}