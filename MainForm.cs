// The launcher's window: a sidebar, and a big picture with three tabs over it (Play, Settings, Log).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Ignition
{
    sealed partial class MainForm : Form
    {
        readonly Package pkg;

        Sidebar sidebar;
        HeroPanel hero;
        TabButton tabPlay, tabMods, tabPrs, tabSaves, tabSettings, tabLog, tabCrash;

        /// <summary>The game starts with Darner, not larp (Settings > Translation layer; fixed while Ignition runs).</summary>
        bool darner => pkg.IsDarner;
        /// <summary>The layer's name, as the texts say it.</summary>
        string LayerName => darner ? "Darner" : "larp";

        /// <summary>The tabs in reading order.</summary>
        TabButton[] TabOrder => new[] { tabPlay, tabMods, tabPrs, tabSaves, tabSettings, tabLog, tabCrash };

        // Play page
        OverlayLabel heroTitle, heroSub, heroStatus, heroFolder;
        PlayButton playButton;
        DotsButton menuButton;
        DropdownBox consoleBox;
        Tile tileSettings, tileLog, tileSaves, tileGame, tileChangelog;
        Tile[] tiles;
        ArrowButton arrowPrev, arrowNext;
        int tileStart, tilesVisible = 3;
        bool seriesS;

        // Settings page
        Panel settingsCard;
        TextBox gameDirBox;
        Label gameDirStatus;
        StopSlider fpsSlider;
        /// <summary>The frame rates the slider stops at; the last, 1000, is unlimited (larp takes up to 1000).</summary>
        static readonly int[] FpsStops = { 30, 40, 50, 60, 75, 90, 120, 144, 165, 240, 1000 };
        BoxCheck budgetDefault;
        NumericUpDown budgetMb;
        Label mbLabel;
        BoxCheck introBox;
        Label backgroundStatus;

        // Log page
        Panel logCard;

        // Crash page
        Panel crashCard, modsCard, prsCard, savesCard;
        ModsPage modsPage;
        PrMergePage prsPage;
        SavesPage savesPage;
        TextBox logBox;

        Process game;
        StreamWriter logWriter;
        readonly object logLock = new object();
        readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        readonly Timer flushTimer = new Timer { Interval = 150 };

        public MainForm(Package pkg)
        {
            this.pkg = pkg;
            PreloadBackground();
            BuildUi();
            LoadSettings();
            LoadBackground();
            ShowPage(tabPlay);
            flushTimer.Tick += (s, e) => FlushLog();
            flushTimer.Start();
        }

        int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

        // ---------------------------------------------------------------- layout

        void BuildUi()
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "Ignition";
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(1240), S(800));
            MinimumSize = new Size(S(1040), S(620));
            FormBorderStyle = FormBorderStyle.None;
            try
            {
                // the whole icon (every size), so the taskbar and Alt+Tab get a sharp one, not a stretched 32px
                using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("icon.ico"))
                    Icon = s != null ? new Icon(s) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }
            PrepareShell();

            hero = new HeroPanel { Dock = DockStyle.Fill };
            sidebar = new Sidebar { Dock = DockStyle.Left, Width = S(278) };
            sidebar.ShowVersion = Package.ReadIni(pkg.LauncherIni).TryGetValue("show_version", out string sv) && sv == "1";
            zoomWithWindow = Package.ReadIni(pkg.LauncherIni).TryGetValue("zoom_with_window", out string zw) && zw == "1";
            string logo = Package.Asset(pkg.Root, "logos", "symbol_logo.png");
            if (File.Exists(logo)) sidebar.Logo = Theme.LoadImage(logo);
            sidebar.ToggleClicked += (s, e) => ToggleSidebar();
            sidebar.RowClicked += row =>
            {
                switch (row)
                {
                    case 0: ShowPage(tabPlay); break;
                    case 1: OpenFolder(pkg.DataDir); break;
                    case 2: OpenPath(pkg.LogFile); break;
                    case 3: OpenGameFolder(); break;
                    case 4: OpenFolder(pkg.Root); break;
                    case 5: OpenChangelog(); break;
                }
            };
            Controls.Add(hero);
            Controls.Add(sidebar);

            tabPlay = new TabButton(L.T("Play"));
            tabMods = new TabButton(L.T("Mods"));
            tabPrs = new TabButton(L.T("PRs"));
            tabSaves = new TabButton(L.T("Saves"));
            tabSettings = new TabButton(L.T("Settings"));
            tabLog = new TabButton(L.T("Log"));
            tabCrash = new TabButton(L.T("Crash"));
            foreach (var t in new[] { tabPlay, tabMods, tabPrs, tabSaves, tabSettings, tabLog, tabCrash })
            {
                var tab = t;
                tab.Click += (s, e) =>
                {
                    if (tab == tabMods) { HoverMenu.CloseOpen(); modsHover.Stop(); SetModsSub(0); } // a click opens the mod browser
                    ShowPage(tab);
                };
                hero.Controls.Add(tab);
            }

            // Play page
            heroTitle = new OverlayLabel(Theme.Hero, Theme.OnPicture) { Text = LayerName };
            string titleLogo = Package.Asset(pkg.Root, "logos", "full_size_logo.png");
            if (File.Exists(titleLogo)) heroTitle.Picture = Theme.LoadImage(titleLogo); // the game's logo, if it is there
            heroSub = new OverlayLabel(Theme.CardTitle, Color.FromArgb(240, 240, 240));
            playButton = new PlayButton();
            playButton.Click += (s, e) => { if (game != null) StopGame(); else if (playButton.NeedsFolder) BrowseGameDir(); else Launch(); };
            heroStatus = new OverlayLabel(Theme.Body, Color.FromArgb(220, 220, 220));
            heroFolder = new OverlayLabel(Theme.Small, Theme.OnPictureMuted) { Cursor = Cursors.Hand, Link = true };
            heroFolder.Click += (s, e) => ShowPage(tabSettings);
            // the console to pretend to be, picked under Play
            consoleBox = new DropdownBox(L.T("CONSOLE"), "Xbox Series X", "Xbox Series S");
            consoleBox.SelectedChanged += (s, e) => SetConsole(consoleBox.SelectedIndex == 1);
            // a row of shortcut tiles; the arrows page through them
            tileSettings = new Tile("\uE713", L.T("Settings"), true);
            tileLog = new Tile("\uE8A5", L.T("Log: the game's output from the last run"), true);
            tileSaves = new Tile("\uE74E", L.T("Saves: your saves, with their pictures"), true);
            tileGame = new Tile("\uE7FC", L.T("Game folder: open it in Explorer"), true);
            tileChangelog = new Tile("\uE81C", L.T("Changelog: what changed in each version"), true);
            tiles = new[] { tileSettings, tileLog, tileSaves, tileGame, tileChangelog };
            tileSettings.Click += (s, e) => ShowPage(tabSettings);
            tileLog.Click += (s, e) => ShowPage(tabLog);
            tileSaves.Click += (s, e) => ShowPage(tabSaves);
            tileGame.Click += (s, e) => OpenGameFolder();
            tileChangelog.Click += (s, e) => OpenChangelog();
            arrowPrev = new ArrowButton(true);
            arrowNext = new ArrowButton(false);
            arrowPrev.Click += (s, e) => { tileStart = Math.Max(0, tileStart - tilesVisible); LayoutHero(); SlideTiles(-1); };
            arrowNext.Click += (s, e) => { tileStart += tilesVisible; LayoutHero(); SlideTiles(1); };
            menuButton = new DotsButton();
            menuButton.Click += (s, e) => ShowPlayMenu();
            hero.Controls.AddRange(new Control[] { heroTitle, heroSub, playButton, menuButton, consoleBox, heroStatus, heroFolder, arrowPrev, arrowNext });
            heroTitle.SendToBack(); // its see-through box reaches past the word: keep it behind Play and the ⋮ button
            hero.Controls.AddRange(tiles);
            BuildPlaytime();
            LoadLayout();

            settingsCard = BuildSettingsCard();
            logCard = BuildLogCard();
            crashCard = BuildCrashCard();
            modsCard = BuildModsCard();
            hero.Controls.Add(modsCard);
            prsCard = BuildPrsCard();
            hero.Controls.Add(prsCard);
            savesCard = BuildSavesCard();
            hero.Controls.Add(savesCard);
            hero.Controls.Add(settingsCard);
            hero.Controls.Add(logCard);
            hero.Controls.Add(crashCard);

            // window buttons, top right
            btnMin = new CaptionButton(CaptionButton.Kind.Minimize);
            btnMax = new CaptionButton(CaptionButton.Kind.Maximize);
            btnClose = new CaptionButton(CaptionButton.Kind.Close);
            btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            btnMax.Click += (s, e) => ToggleMaximize();
            btnClose.Click += (s, e) => Close();
            hero.Controls.AddRange(new Control[] { btnMin, btnMax, btnClose });
            BuildShell();
            hero.PictureChanged += img => sidebar.Thumb = img;
            sidebar.BeforeThumb = hero.WaitPicture;
            MakeWindowHandle(hero);
            MakeWindowHandle(sidebar);

            hero.Resize += (s, e) => LayoutHero();
            ResumeLayout(true);
            LayoutHero();
        }

        /// <summary>Scaled for the screen and for how much bigger than 1240 x 800 the window is.</summary>
        int Z(float v) => S(v * Theme.Zoom);

        readonly Dictionary<Control, Font> designFonts = new Dictionary<Control, Font>();
        bool zooming, zoomWithWindow;

        /// <summary>Grows everything with the window: the hero, tiles, tabs and sidebar, and the Settings and
        /// Log cards (their fonts and spacing).</summary>
        void UpdateZoom()
        {
            if (zooming || WindowState == FormWindowState.Minimized) return;
            var c = ClientSize;
            if (c.Width <= 0 || c.Height <= 0) return;
            // a bigger window gives more room, not bigger text: growing everything with the window zoomed the page in
            // when maximized and made every resize slow (each card and font scaled again). Only launcher.ini's
            // zoom_with_window = 1 brings the growing back.
            float z = 1f;
            if (zoomWithWindow)
            {
                z = Math.Min(c.Width / (float)S(1240), c.Height / (float)S(800));
                z = (float)Math.Round(Math.Max(1f, Math.Min(2.5f, z)) * 20) / 20f; // steps of 5%
            }
            if (Math.Abs(z - Theme.Zoom) < 0.001f) return;
            zooming = true;
            try
            {
                float ratio = z / Theme.Zoom;
                Theme.Zoom = z;
                SuspendLayout();
                sidebar.Width = sidebarClosed ? Z(100) : Z(278);
                foreach (var card in Cards) CaptureFonts(card);
                foreach (var card in Cards)
                {
                    card.SuspendLayout();
                    card.Scale(new SizeF(ratio, ratio));
                    ZoomFonts(card);
                    card.ResumeLayout(true);
                }
                ResumeLayout(true);
                InvalidateAll(this);
            }
            finally { zooming = false; }
        }

        void CaptureFonts(Control parent)
        {
            foreach (Control ch in parent.Controls)
            {
                if (!designFonts.ContainsKey(ch)) designFonts[ch] = ch.Font;
                CaptureFonts(ch);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            FinishSidebar();
            FinishCardSlide();
            if (!liveSizing) UpdateZoom(); // before the base lays out the docked sidebar and picture
            base.OnResize(e);
        }

        // While an edge is dragged, the zoom waits for the drop: zooming scales every card and its fonts, which made
        // dragging slow and jumpy. The picture, the tabs and the card on screen still follow the edge.
        bool liveSizing;
        protected override void OnResizeBegin(EventArgs e) { liveSizing = true; base.OnResizeBegin(e); }
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (!liveSizing) return;
            liveSizing = false;
            var before = Theme.Zoom;
            UpdateZoom();
            if (Theme.Zoom != before) { PerformLayout(); LayoutHero(); }
        }

        void ZoomFonts(Control parent)
        {
            foreach (Control ch in parent.Controls)
            {
                if (!designFonts.TryGetValue(ch, out var f)) designFonts[ch] = f = ch.Font;
                ch.Font = Theme.Z(f);
                ZoomFonts(ch);
            }
        }

        static void InvalidateAll(Control c) { c.Invalidate(); foreach (Control ch in c.Controls) InvalidateAll(ch); }

        void LayoutHero()
        {
            Anim.FinishAll(); // anything still sliding goes home first, so the layout starts from rest
            hero.ShadeKind = Shelled ? (ShellKind == "showcase" ? "showcase" : "none") : playLayout == "centered" ? "middle" : "left";
            int W = hero.ClientSize.Width, H = hero.ClientSize.Height;
            if (W <= 0 || H <= 0) return;
            if (Shelled) hero.SetPictureSpan(W, W);
            else hero.SetPictureSpan(ClientSize.Width - Z(278), ClientSize.Width - Z(100));
            Rectangle? shellCards = null;

            using (var g = hero.CreateGraphics())
            {
                // small window buttons in the corner, tabs below them
                int bw = Z(30), bh = Z(26);
                btnClose.Bounds = new Rectangle(W - bw, 0, bw, bh);
                btnMax.Bounds = new Rectangle(W - bw * 2, 0, bw, bh);
                btnMin.Bounds = new Rectangle(W - bw * 3, 0, bw, bh);
                int x = W - Z(56), tabGap = TabGap(g, x - Z(24), Z(44), Z(12));
                foreach (var t in TabOrder.Reverse())
                {
                    var sz = t.Preferred(g);
                    x -= sz.Width;
                    t.Bounds = new Rectangle(x, Z(65) - sz.Height / 2, sz.Width, sz.Height);
                    x -= tabGap;
                }

                if (Shelled)
                {
                    shellCards = LayoutShell(g, W, H);
                    goto Cards;
                }

                if (playLayout == "centered")
                {
                    menuButton.Visible = tabPlay.Selected;
                    LayoutCentered(g, W, H);
                    LayoutTiles(W, W, Z(161), Z(441), Z(275), Z(25), 1);
                    foreach (var tile in tiles) tile.Visible = false;
                    arrowPrev.Visible = arrowNext.Visible = false;
                    goto Cards;
                }

                // Play page: the title with Play under it on the left, and the row of tiles beside them
                int left = Z(58), top = Z(161);
                playButton.Bounds = new Rectangle(left, Z(359), Z(207), Z(63));
                menuButton.Bounds = new Rectangle(playButton.Right + Z(5), playButton.Top, Z(49), Z(63));
                menuButton.Visible = tabPlay.Selected;
                if (heroTitle.Picture != null)
                {
                    var ps = heroTitle.PictureSize(Z(200));
                    heroTitle.Bounds = new Rectangle(left - Z(4), playButton.Top - ps.Height - Z(20), ps.Width, ps.Height);
                }
                else
                {
                    var ts = heroTitle.Measure(g, W);
                    heroTitle.Bounds = new Rectangle(left - Z(6), playButton.Top - ts.Height + Z(8), ts.Width, ts.Height);
                }
                consoleBox.Bounds = new Rectangle(left, playButton.Bottom + Z(12), menuButton.Right - left, Z(54));
                int y = consoleBox.Bottom + Z(14);
                int x0 = Math.Max(heroTitle.Right, menuButton.Right) + Z(58);
                int textW = x0 - left - Z(20);
                var ss = heroSub.Measure(g, textW);
                heroSub.Bounds = new Rectangle(left + Z(1), y, textW, ss.Height);
                y = heroSub.Bottom + Z(4);
                var st = heroStatus.Measure(g, textW);
                heroStatus.Bounds = new Rectangle(left + Z(1), y, textW, st.Height);
                y = heroStatus.Bottom + Z(3);
                var fs = heroFolder.Measure(g, textW);
                heroFolder.Bounds = new Rectangle(left + Z(1), y, Math.Min(fs.Width, textW), fs.Height);
                if (playLayout == "minimal") textW = Math.Min(W - left - Z(40), Z(720));
                LayoutPlaytimeLeft(g, left, heroFolder.Bottom, textW);

                int tw = Z(441), th = Z(275), gap = Z(25);
                int count = Math.Max(1, (W - x0 + gap) / (tw + gap)); // whole tiles; the next one shows cut off
                LayoutTiles(W, x0, top, tw, th, gap, count);
                if (playLayout == "minimal")
                {
                    foreach (var tile in tiles) tile.Visible = false;
                    arrowPrev.Visible = arrowNext.Visible = false;
                }
            }
            Cards:

            // Settings and Log: a dark card over the picture
            var area = shellCards ?? new Rectangle(Z(40), Z(110), W - Z(80), H - Z(110) - Z(40));
            var settingsBounds = new Rectangle(area.X, area.Y, Math.Min(Z(940), area.Width), area.Height);
            // The cards stay shown, parked out of sight when not on screen: hiding and showing them made them
            // lay out all their controls again, a visible pause before each slide.
            var logBounds = area;
            // parked cards keep their size: resizing one lays out every control on it, which is slow
            Rectangle Parked(Panel card, Rectangle r) => CardOnScreen(card) ? r : new Rectangle(-card.Width - Z(200), card.Top, card.Width, card.Height);
            var crashBounds = Parked(crashCard, settingsBounds);
            var modsBounds = Parked(modsCard, area);
            var prsBounds = Parked(prsCard, area);
            var savesBounds = Parked(savesCard, area);
            settingsBounds = Parked(settingsCard, settingsBounds);
            logBounds = Parked(logCard, logBounds);
            if (settingsCard.Bounds != settingsBounds) settingsCard.Bounds = settingsBounds;
            if (logCard.Bounds != logBounds) logCard.Bounds = logBounds;
            if (crashCard.Bounds != crashBounds) crashCard.Bounds = crashBounds;
            if (modsCard.Bounds != modsBounds) modsCard.Bounds = modsBounds;
            if (prsCard.Bounds != prsBounds) prsCard.Bounds = prsBounds;
            if (savesCard.Bounds != savesBounds) savesCard.Bounds = savesBounds;
        }

        /// <summary>The gap between the tabs of a row <paramref name="span"/> wide: the design's own <paramref name="gap"/>,
        /// smaller (down to <paramref name="min"/>) when the window is too narrow for it, so every tab, Play too, stays on screen.</summary>
        int TabGap(Graphics g, int span, int gap, int min)
        {
            int sum = TabOrder.Sum(t => t.Preferred(g).Width);
            return Math.Max(min, Math.Min(gap, (span - sum) / (TabOrder.Length - 1)));
        }

        /// <summary>Shows <paramref name="count"/> tiles from tileStart on, and the arrows when there are more.</summary>
        void LayoutTiles(int W, int x0, int y0, int tw, int th, int gap, int count)
        {
            tilesVisible = count;
            tileStart = Math.Max(0, Math.Min(tileStart, tiles.Length - count));
            bool play = tabPlay.Selected;
            for (int i = 0; i < tiles.Length; i++)
            {
                bool show = play && i >= tileStart && i <= tileStart + count && x0 + (i - tileStart) * (tw + gap) < W;
                tiles[i].Visible = show;
                if (show) tiles[i].Bounds = new Rectangle(x0 + (i - tileStart) * (tw + gap), y0, tw, th);
            }
            int a = Z(40), ay = y0 + (th - Z(40)) / 2 - a / 2; // middle of the tile's picture
            arrowPrev.Bounds = new Rectangle(x0 - a - Z(9), ay, a, a);
            arrowNext.Bounds = new Rectangle(W - a - Z(3), ay, a, a);
            arrowPrev.BringToFront(); arrowNext.BringToFront();
            arrowPrev.Visible = play && tileStart > 0;
            arrowNext.Visible = play && tileStart + count < tiles.Length;
        }

        void OpenGameFolder()
        {
            string dir = gameDirBox.Text.Trim();
            if (Package.IsGameDir(dir)) OpenFolder(dir); else ShowPage(tabSettings);
        }

        CaptionButton btnMin, btnMax, btnClose;

        void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            else
            {
                MaximizedBounds = Screen.FromHandle(Handle).WorkingArea; // keep the taskbar visible
                WindowState = FormWindowState.Maximized;
            }
            btnMax.Maximized = WindowState == FormWindowState.Maximized;
            btnMax.Invalidate();
        }

        // Without a title bar, the window is moved by dragging the top of the picture and
        // resized by dragging its edges.
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                  HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        /// <summary>How far down the picture can be dragged to move the window: the top bar, in the designs that have one.</summary>
        int DragHeight => !Shelled ? S(40) : ShellKind == "library" ? Z(100) : Z(60);

        int HitTest(Control c, Point p)
        {
            if (WindowState == FormWindowState.Maximized) return c == hero && p.Y < DragHeight ? HTCAPTION : 0;
            var f = PointToClient(c.PointToScreen(p));
            int m = S(6);
            bool l = f.X < m, r = f.X >= ClientSize.Width - m, t = f.Y < m, b = f.Y >= ClientSize.Height - m;
            if (t && l) return HTTOPLEFT;
            if (t && r) return HTTOPRIGHT;
            if (b && l) return HTBOTTOMLEFT;
            if (b && r) return HTBOTTOMRIGHT;
            if (l) return HTLEFT;
            if (r) return HTRIGHT;
            if (t) return HTTOP;
            if (b) return HTBOTTOM;
            return c == hero && p.Y < DragHeight ? HTCAPTION : 0;
        }

        void MakeWindowHandle(Control c)
        {
            c.MouseMove += (s, e) =>
            {
                switch (HitTest(c, e.Location))
                {
                    case HTLEFT: case HTRIGHT: c.Cursor = Cursors.SizeWE; break;
                    case HTTOP: case HTBOTTOM: c.Cursor = Cursors.SizeNS; break;
                    case HTTOPLEFT: case HTBOTTOMRIGHT: c.Cursor = Cursors.SizeNWSE; break;
                    case HTTOPRIGHT: case HTBOTTOMLEFT: c.Cursor = Cursors.SizeNESW; break;
                    default: c.Cursor = Cursors.Default; break;
                }
            };
            c.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                int hit = HitTest(c, e.Location);
                if (hit == 0) return;
                if (hit == HTCAPTION && e.Clicks == 2) { ToggleMaximize(); return; }
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hit, IntPtr.Zero);
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000 | 0x00080000; // WS_MINIMIZEBOX, WS_SYSMENU: minimize from the taskbar
                cp.ClassStyle |= 0x20000;            // CS_DROPSHADOW
                return cp;
            }
        }


        TabButton currentPage;

        int modUpdatesSaid; // how many mod updates the Play page has told about

        void ShowPage(TabButton tab)
        {
            FinishCardSlide();
            bool changed = currentPage != tab;
            // To a card: everything changes with drawing switched off (else the card, moved into place, flashed
            // in full for an instant before its picture covered it and faded it in); then only the picture shows.
            bool quiet = changed && Visible && tab != tabPlay && WindowState != FormWindowState.Minimized;
            if (quiet) SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            // from one card to the other: the one going stays in the picture under the one coming, so the page
            // doesn't show through between them
            if (quiet && currentPage != tabPlay)
            {
                var from = CardOf(currentPage);
                try { outgoing = (PaintTree(from, new HashSet<Control>()), from.Location); } catch { outgoing = null; }
            }
            try { SwitchPage(tab, changed); }
            finally
            {
                if (quiet)
                {
                    SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    // the window as it was stays on screen until the picture covers the page
                    RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_VALIDATE | RDW_ALLCHILDREN);
                    outgoing?.pic.Dispose(); outgoing = null;
                    if (cardMotion != null) { cardMotion.View.Invalidate(); cardMotion.View.Update(); }
                    else RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                }
            }
        }

        (GdiBitmap pic, Point at)? outgoing; // the card being left, for the next card's motion

        void SwitchPage(TabButton tab, bool changed)
        {
            currentPage = tab;
            tabPlay.Selected = tab == tabPlay;
            tabSettings.Selected = tab == tabSettings;
            tabLog.Selected = tab == tabLog;
            tabCrash.Selected = tab == tabCrash;
            tabMods.Selected = tab == tabMods;
            if (tab == tabMods) { if (modsSub == 0) modsPage.Opened(); else ReShadeOpened(); }
            tabPrs.Selected = tab == tabPrs;
            if (tab == tabPrs) { prsPage.Opened(); BeginInvoke((Action)(() => { sidebar.Invalidate(true); hero.Invalidate(true); prsCard.Invalidate(true); })); }
            tabSaves.Selected = tab == tabSaves;
            if (tab == tabSaves) savesPage.Opened();
            foreach (var c in PlayControls) c.Visible = tab == tabPlay;
            foreach (var card in Cards)
                if (card.ContainsFocus && CardOf(tab) != card) ActiveControl = null;
            if (tab == tabLog) { logBox.SelectionStart = logBox.TextLength; logBox.ScrollToCaret(); }
            if (changed) UpdatePresence();
            LayoutHero(); // the tiles and arrows show on the Play page only
            if (changed && Visible) AnimatePage(tab);
        }

        // ---------------------------------------------------------------- animation (the layout is untouched:
        // each piece eases in from a small offset to the place LayoutHero gave it)

        // not quite 0: a window with no opacity at all lets clicks through to the window behind it
        protected override void OnLoad(EventArgs e)
        {
            Opacity = 1 / 255.0;
            if (ReopenAt is Rectangle at)
            {
                // started again by Restart: where the old window was, on the Settings page
                StartPosition = FormStartPosition.Manual;
                Bounds = at;
                ShowPage(tabSettings);
            }
            base.OnLoad(e);
            if (ReopenAt != null && ReopenMaximized) ToggleMaximize();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PlayOpening(ReopenAt != null ? Quiet : opening); // started again by Restart: the page just fades in
            ComeForward();
            // once the opening animation is over, draw the sidebar's pictures once and throw them away, so the
            // first click on its toggle doesn't wait for the drawing code to load
            var warm = new Timer { Interval = 1500 };
            warm.Tick += (s, ev) =>
            {
                if (intro != null) return; // after the opening
                warm.Dispose();
                if (IsDisposed || sidebarMotion != null) return;
                if (sidebar.Visible) using (var a = PaintTree(sidebar, new HashSet<Control>())) a.Fade(a.Hdc, 0, 0, 0, 0, 1, 1, 128);
                using (var b = Sprite(tabPlay)) { }
                using (var p = PieceHero()) using (var c = p.Compose(new HashSet<Control>())) { }
                WarmSettingsPage();
            };
            warm.Start();
            StartUpdateWatch();
            if (GitHubChecksOn) { StartGitHubCheck(manual: false); modsPage.CheckVise(); modsPage.Scan(false); }
            string driverWarn = Tools.DriverWarning(Tools.MainGpu(Tools.Gpus()));
            if (driverWarn != null) SetStatus(driverWarn, Theme.PictureWarn);
            if (CarriedFrom != null) SetStatus(L.F("Ignition brought your settings and saves over from {0}.", CarriedFrom), Theme.Good);
            if (FreshInstall) OfferShortcut();
            UpdateCacheNote();
            UpdatePresence();
        }

        /// <summary>Puts the window in front and gives it the focus. The window starts clear (Opacity 0) and a clear
        /// window lets clicks through: a click while it starts (the end of a double-click, say) went to the window
        /// behind, which then kept the focus and covered the launcher, so it seemed not to open at all.</summary>
        void ComeForward()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true;  // raises it above the others even when Windows won't hand over the focus
            TopMost = false;
            Activate();
        }

        /// <summary>Lays out and draws the Settings page once, unseen (drawing switched off, then the window marked
        /// as drawn: it looks the same before and after), so the first time it is opened isn't slowed by work
        /// done only the first time (~100 ms).</summary>
        void WarmSettingsPage()
        {
            if (currentPage != tabPlay || cardMotion != null || intro != null) return;
            SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                currentPage = tabSettings;
                foreach (var c in PlayControls) c.Visible = false;
                LayoutHero();
                using (var sc = PaintTree(settingsCard, new HashSet<Control>())) { }
                using (var pg = PaintAlone(hero)) { }
            }
            catch { }
            finally
            {
                currentPage = tabPlay;
                foreach (var c in PlayControls) c.Visible = true;
                LayoutHero();
                SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_VALIDATE | RDW_ALLCHILDREN);
            }
        }

        void AnimatePage(TabButton tab)
        {
            if (tab == tabPlay)
            {
                int i = 0;
                foreach (var c in new Control[] { heroTitle, playButton, menuButton, consoleBox, heroSub, heroStatus, heroFolder, playtimeCaption, playtimeValue }.Concat(shellPlay))
                    if (c.Visible && !shellChrome.Contains(c)) Anim.Slide(c, -Z(22), 0, 340, i++ * 30);
                int j = 0;
                foreach (var t in tiles)
                    if (t.Visible) Anim.Slide(t, 0, Z(28), 380, 70 + j++ * 60);
            }
            else SlideCard(CardOf(tab));
        }

        bool sidebarClosed;
        SidebarMotion sidebarMotion;
        int sidebarMoves;

        /// <summary>The sidebar and the page beside it, pictured at both widths and eased between, so every frame
        /// is a few copies of finished pictures (laying the page out again each frame was too slow to be smooth).</summary>
        sealed class SidebarMotion
        {
            public FrameView View;
            public GdiBitmap Frame, SideOpen, SideShut, HeroOpen, HeroShut;
            public readonly List<(GdiBitmap pic, Point at)> Fixed = new List<(GdiBitmap, Point)>();
            public int Open, Shut;

            public void Compose(int w)
            {
                int H = Frame.Height;
                float f = Math.Max(0f, Math.Min(1f, (w - Shut) / (float)(Open - Shut))); // 1 = open
                IntPtr hdc = Frame.Hdc;
                // the page: its left edge follows the sidebar's, cross-faded between its two layouts
                HeroShut.Blit(hdc, w, 0, 0, 0, HeroShut.Width, H);
                HeroOpen.Fade(hdc, w, 0, 0, 0, HeroOpen.Width, H, (byte)Math.Round(255 * f));
                // the sidebar: the open one cut at the edge, the closed one fading over it
                SideOpen.Blit(hdc, 0, 0, 0, 0, w, H);
                SideShut.Fade(hdc, 0, 0, 0, 0, Math.Min(w, SideShut.Width), H, (byte)Math.Round(255 * (1 - f)));
                // what stays put (the tabs and the window buttons by the right edge)
                foreach (var (pic, at) in Fixed) pic.Blend(hdc, at.X, at.Y, 0, 0, pic.Width, pic.Height);
            }

            public void Dispose()
            {
                foreach (var b in new[] { Frame, SideOpen, SideShut, HeroOpen, HeroShut }) b?.Dispose();
                foreach (var (pic, _) in Fixed) pic.Dispose();
            }
        }

        /// <summary>The picture panel drawn in pieces: itself, and each control on it (bottom of the z-order first),
        /// so it can be put together again leaving some of them out.</summary>
        sealed class PagePieces : IDisposable
        {
            public GdiBitmap Back;
            public readonly List<(Control c, GdiBitmap pic, Point at)> Kids = new List<(Control, GdiBitmap, Point)>();

            public GdiBitmap Compose(ICollection<Control> skip)
            {
                var b = new GdiBitmap(Back.Width, Back.Height);
                Back.Blit(b.Hdc, 0, 0, 0, 0, Back.Width, Back.Height);
                foreach (var (c, pic, at) in Kids)
                    if (!skip.Contains(c)) pic.Blit(b.Hdc, at.X, at.Y, 0, 0, pic.Width, pic.Height);
                return b;
            }

            public void Dispose() { Back.Dispose(); foreach (var k in Kids) k.pic.Dispose(); }
        }

        void SetSidebar(bool closed)
        {
            sidebarClosed = closed;
            sidebar.ArrowRight = closed;
            sidebar.Collapsed = closed;
            sidebar.Width = closed ? Z(100) : Z(278);
            PerformLayout();
        }

        /// <summary>Opens or closes the sidebar, easing its width; the page beside it follows.</summary>
        void ToggleSidebar()
        {
            FinishSidebar();
            Anim.FinishAll();
            var size = ClientSize;
            bool closing = !sidebarClosed;
            if (size.Width <= 0 || size.Height <= 0 || WindowState == FormWindowState.Minimized) { SetSidebar(closing); return; }

            var m = new SidebarMotion { Open = Z(278), Shut = Z(100) };
            var none = new HashSet<Control>();
            // the window as it is now: pictured, then shown over everything while the layout changes below it
            var before = HeroBounds();
            var side0 = PaintTree(sidebar, none);
            var page0 = PieceHero();
            m.Frame = new GdiBitmap(size.Width, size.Height);
            side0.Blit(m.Frame.Hdc, 0, 0, 0, 0, side0.Width, side0.Height);
            using (var all = page0.Compose(none)) all.Blit(m.Frame.Hdc, hero.Left, hero.Top, 0, 0, all.Width, all.Height);
            m.View = new FrameView { Bounds = new Rectangle(Point.Empty, size), Frame = m.Frame };
            Controls.Add(m.View);
            m.View.BringToFront();
            m.View.Update();

            // the window as it will be
            SetSidebar(closing);
            var after = HeroBounds();
            var side1 = PaintTree(sidebar, none);
            // controls that sit in the same place either way are drawn once, on top, and do not move
            var still = new HashSet<Control>();
            foreach (var kv in after)
                if (kv.Key is OverlayControl && before.TryGetValue(kv.Key, out var r) && r == kv.Value) still.Add(kv.Key);
            foreach (var c in still) m.Fixed.Add((Sprite(c), after[c].Location));
            GdiBitmap hero0, hero1;
            using (page0) hero0 = page0.Compose(still);
            using (var page1 = PieceHero()) hero1 = page1.Compose(still);
            if (closing) { m.SideShut = side1; m.HeroShut = hero1; m.SideOpen = side0; m.HeroOpen = hero0; }
            else { m.SideOpen = side1; m.HeroOpen = hero1; m.SideShut = side0; m.HeroShut = hero0; }

            // the live window is hidden under the picture until the end: no need to paint it before then
            RedrawWindow(sidebar.Handle, IntPtr.Zero, IntPtr.Zero, RDW_VALIDATE | RDW_ALLCHILDREN);
            RedrawWindow(hero.Handle, IntPtr.Zero, IntPtr.Zero, RDW_VALIDATE | RDW_ALLCHILDREN);

            int from = closing ? m.Open : m.Shut, to = closing ? m.Shut : m.Open;
            sidebarMotion = m;
            double start = -1;
            const int ms = 300;
            Anim.Run(() =>
            {
                if (sidebarMotion != m || IsDisposed) return false;
                if (start < 0) start = Anim.Now; // from the first frame shown, so none of the motion is skipped
                float t = (float)Math.Min(1, (Anim.Now - start) / ms);
                float e = t < 0.5f ? 4 * t * t * t : 1 - (float)Math.Pow(-2 * t + 2, 3) / 2;
                m.Compose(from + (int)Math.Round((to - from) * e));
                m.View.Invalidate();
                m.View.Update();
                if (t < 1) return true;
                FinishSidebar();
                return false;
            });
        }

        /// <summary>Ends the sidebar's motion at once: the real controls (already in their new places) show.</summary>
        void FinishSidebar()
        {
            var m = sidebarMotion;
            if (m == null) return;
            sidebarMotion = null;
            // swap the picture for the live window without a blank frame between: the last picture is what
            // the live window paints, so drawing it over the old pixels shows no change
            SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            Controls.Remove(m.View);
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
            m.View.Dispose();
            m.Dispose();
        }

        const int WM_SETREDRAW = 0x000B, RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_VALIDATE = 0x8, RDW_NOCHILDREN = 0x40,
                  RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100, RDW_FRAME = 0x400;
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, int flags);

        /// <summary>Where each control on the picture is, in the window.</summary>
        Dictionary<Control, Rectangle> HeroBounds()
        {
            var d = new Dictionary<Control, Rectangle>();
            var area = new Rectangle(Point.Empty, hero.ClientSize);
            foreach (Control c in hero.Controls)
                if (c.Visible && c.Bounds.IntersectsWith(area))
                    d[c] = new Rectangle(c.Left + hero.Left, c.Top + hero.Top, c.Width, c.Height);
            return d;
        }

        PagePieces PieceHero()
        {
            var p = new PagePieces { Back = PaintAlone(hero) };
            var area = new Rectangle(Point.Empty, hero.ClientSize);
            for (int i = hero.Controls.Count - 1; i >= 0; i--)
            {
                var ch = hero.Controls[i];
                if (ch.Visible && ch.Bounds.IntersectsWith(area)) p.Kids.Add((ch, PaintTree(ch, new HashSet<Control>()), ch.Location));
            }
            return p;
        }

        static bool IsNative(Control c) =>
            c is TextBoxBase || c is UpDownBase || c is ListControl || c is ScrollBar || c is ProgressBar || c is TrackBar;

        /// <summary>A control as it shows on screen (without the controls on it), drawn into a picture of its own.</summary>
        GdiBitmap PaintAlone(Control c, Color? on = null)
        {
            var b = new GdiBitmap(Math.Max(1, c.Width), Math.Max(1, c.Height));
            if (IsNative(c))
            {
                using (var bmp = new Bitmap(b.Width, b.Height))
                {
                    c.DrawToBitmap(bmp, new Rectangle(0, 0, b.Width, b.Height));
                    using (var g = Graphics.FromHdc(b.Hdc)) g.DrawImageUnscaled(bmp, 0, 0);
                }
                return b;
            }
            // a scroll bar (outside the client area, so not drawn below) is left in the control's colour, not black
            if (c.ClientSize != c.Size && c.BackColor.A == 255) b.Fill(0, 0, b.Width, b.Height, c.BackColor);
            using (var g = Graphics.FromHdc(b.Hdc))
            using (var pe = new PaintEventArgs(g, new Rectangle(Point.Empty, c.ClientSize)))
            {
                if (on is Color bg) g.Clear(bg); // a see-through control's own drawing only, on a plain colour
                else InvokePaintBackground(c, pe);
                InvokePaint(c, pe);
            }
            return b;
        }

        /// <summary>A control with the controls on it, as the screen stacks them, leaving out <paramref name="skip"/>.</summary>
        GdiBitmap PaintTree(Control c, ICollection<Control> skip)
        {
            var b = PaintAlone(c);
            if (IsNative(c)) return b;
            var area = new Rectangle(Point.Empty, c.ClientSize);
            for (int i = c.Controls.Count - 1; i >= 0; i--) // bottom of the z-order first
            {
                var ch = c.Controls[i];
                if (!ch.Visible || skip.Contains(ch) || !ch.Bounds.IntersectsWith(area)) continue;
                using (var cb = PaintTree(ch, skip)) cb.Blit(b.Hdc, ch.Left, ch.Top, 0, 0, cb.Width, cb.Height);
            }
            return b;
        }

        /// <summary>A see-through control's own drawing, with its see-through parts clear: painted once on black
        /// and once on white, how much the two differ is how clear each pixel is.</summary>
        GdiBitmap Sprite(Control c)
        {
            using (var black = PaintAlone(c, Color.Black))
            using (var white = PaintAlone(c, Color.White))
            {
                int n = black.Width * black.Height * 4;
                var k = new byte[n]; var w = new byte[n];
                Marshal.Copy(black.Bits, k, 0, n);
                Marshal.Copy(white.Bits, w, 0, n);
                for (int i = 0; i < n; i += 4)
                {
                    int diff = (w[i] - k[i] + w[i + 1] - k[i + 1] + w[i + 2] - k[i + 2]) / 3;
                    int a = Math.Max(0, Math.Min(255, 255 - diff));
                    k[i] = (byte)Math.Min(a, (int)k[i]); // on black, the colour is already multiplied by its alpha
                    k[i + 1] = (byte)Math.Min(a, (int)k[i + 1]);
                    k[i + 2] = (byte)Math.Min(a, (int)k[i + 2]);
                    k[i + 3] = (byte)a;
                }
                var s = new GdiBitmap(black.Width, black.Height);
                Marshal.Copy(k, 0, s.Bits, n);
                return s;
            }
        }


        /// <summary>Whether a card belongs where the layout puts it (its page is shown and it isn't mid-slide).</summary>
        bool CardOnScreen(Panel card) => card != null && CardOf(currentPage) == card;

        /// <summary>The card a tab shows (null for Play).</summary>
        Panel CardOf(TabButton tab) => tab == tabSettings ? settingsCard : tab == tabLog ? logCard : tab == tabCrash ? crashCard : tab == tabMods ? modsCard : tab == tabPrs ? prsCard : tab == tabSaves ? savesCard : null;
        Panel[] Cards => new[] { settingsCard, logCard, crashCard, modsCard, prsCard, savesCard };

        /// <summary>Slides a picture of the card up into place, then puts the real card back.</summary>
        /// <summary>Brings a card in: a picture of it eases up a little and fades in over the page, the way the
        /// sidebar and the opening move (moving the live card, a few dozen windows, stuttered, and they all
        /// painted at once at the end). The real card is in its place all along, under the picture.</summary>
        void SlideCard(Panel card)
        {
            FinishCardSlide();
            var home = card.Bounds;
            if (home.Width <= 0 || home.Height <= 0 || home.X < 0 || !hero.IsHandleCreated) return;
            GdiBitmap page, pic;
            try
            {
                // the page under the card: the picture and what is on it, without the card
                page = PaintAlone(hero);
                var area = new Rectangle(Point.Empty, hero.ClientSize);
                for (int i = hero.Controls.Count - 1; i >= 0; i--)
                {
                    var c = hero.Controls[i];
                    if (c == card || !c.Visible || !c.Bounds.IntersectsWith(area)) continue;
                    using (var cp = PaintTree(c, new HashSet<Control>())) cp.Blit(page.Hdc, c.Left, c.Top, 0, 0, cp.Width, cp.Height);
                }
                pic = PaintTree(card, new HashSet<Control>());
            }
            catch (Exception ex) { Log("card slide: " + ex.Message); return; }

            var m = new CardMotion { Page = page, Card = pic, Home = home.Location, Rise = Z(24), Live = card };
            if (outgoing is var o && o.HasValue) { m.Old = o.Value.pic; m.OldAt = o.Value.at; outgoing = null; }
            m.Frame = new GdiBitmap(page.Width, page.Height);
            m.Compose(0);
            m.View = new FrameView { Bounds = hero.Bounds, Frame = m.Frame };
            Controls.Add(m.View);
            m.View.BringToFront();
            cardMotion = m;
            // shown by ShowPage once drawing is back on; the live page under it isn't painted before the end

            double start = -1;
            const int ms = 280;
            Anim.Run(() =>
            {
                if (cardMotion != m || IsDisposed) return false;
                if (start < 0) start = Anim.Now;
                float t = (float)Math.Min(1, (Anim.Now - start) / ms);
                m.Compose(Anim.Ease(t));
                m.View.Invalidate();
                m.View.Update();
                if (t < 1) return true;
                m.Finished = true;
                FinishCardSlide();
                return false;
            });
        }

        /// <summary>Repaints the Windows-drawn controls in <paramref name="c"/> (text and number boxes) and the scroll
        /// bars of scrolling panels, leaving the rest as it is on screen.</summary>
        void RedrawNative(Control c)
        {
            foreach (Control ch in c.Controls)
            {
                if (!ch.Visible || !ch.IsHandleCreated) continue;
                if (IsNative(ch)) { RedrawWindow(ch.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN); continue; }
                if (ch is ScrollableControl sc && sc.AutoScroll && ch.ClientSize != ch.Size)
                    RedrawWindow(ch.Handle, IntPtr.Zero, IntPtr.Zero, RDW_FRAME | RDW_INVALIDATE | RDW_NOCHILDREN);
                RedrawNative(ch);
            }
        }

        sealed class CardMotion : IDisposable
        {
            public FrameView View;
            public GdiBitmap Frame, Page, Card;
            public Point Home;
            public int Rise;
            public bool Finished; // shown to the end (its last frame is the finished page)
            public Panel Live;    // the card itself

            /// <summary>The card <paramref name="e"/> of the way in (0 = not shown, 1 = in place).</summary>
            public GdiBitmap Old;   // the card being left, if any: it fades out under the new one
            public Point OldAt;

            public void Compose(float e)
            {
                Page.Blit(Frame.Hdc, 0, 0, 0, 0, Page.Width, Page.Height);
                if (Old != null)
                    Old.Fade(Frame.Hdc, OldAt.X, OldAt.Y, 0, 0, Old.Width, Old.Height, (byte)Math.Round(255 * Math.Min(1f, Math.Max(0f, 2 - 2 * e))));
                Card.Fade(Frame.Hdc, Home.X, Home.Y + (int)Math.Round(Rise * (1 - e)), 0, 0, Card.Width, Card.Height,
                          (byte)Math.Round(255 * Math.Min(1f, e * 1.6f)));
            }

            public void Dispose() { Frame?.Dispose(); Page?.Dispose(); Card?.Dispose(); Old?.Dispose(); }
        }

        CardMotion cardMotion;

        /// <summary>Ends a card's motion at once: the picture goes and the live page (just like it) shows.</summary>
        void FinishCardSlide()
        {
            var m = cardMotion;
            if (m == null) return;
            cardMotion = null;
            // The card isn't repainted: the last frame shows it as its live controls would draw it, and painting its
            // few dozen controls took ~50 ms, a hitch just as the motion ended. The page around it (the picture,
            // the tabs, which changed during the motion) is redrawn, which is quick.
            SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            Controls.Remove(m.View);
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(hero.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
            if (m.Finished && m.Live != null && !m.Live.IsDisposed)
            {
                RedrawWindow(m.Live.Handle, IntPtr.Zero, IntPtr.Zero, RDW_VALIDATE | RDW_ALLCHILDREN);
                // what the picture can't show right (Windows' own text and number boxes came out black, and
                // scroll bars): those few are drawn for real
                RedrawNative(m.Live);
                // the mods page fills in while the card moves (the list arrives from the web): what changed then
                // was dropped with the motion, so it's drawn for real
                if (m.Live == modsCard) RedrawWindow(modsPage.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
                if (m.Live == prsCard) RedrawWindow(prsPage.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
                if (m.Live == savesCard) RedrawWindow(savesPage.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN);
            }
            hero.Update();
            m.View.Dispose();
            m.Dispose();
        }

        /// <summary>After paging with the arrows: the new tiles come in from the side they were behind.</summary>
        void SlideTiles(int dir)
        {
            int j = 0;
            foreach (var t in tiles)
                if (t.Visible) Anim.Slide(t, dir * Z(80), 0, 320, j++ * 40);
        }

        /// <summary>A card over the picture styled like the popups: the header with the mark, a title and a
        /// line, and under it the body, lined up with the title.</summary>
        Panel DarkCard(string title, out Panel body, bool scroll)
        {
            var card = new Panel { BackColor = Theme.Dialog };
            // the designs with their own arrangement round the card's corners, like the rest of their pieces
            float radius = Shelled ? S(9 * Design.Current.Round) : 0;
            card.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.DialogLine))
                    if (radius > 0)
                        using (var path = Theme.RoundedExact(new RectangleF(0, 0, card.Width - 1, card.Height - 1), radius))
                        {
                            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            e.Graphics.DrawPath(pen, path);
                        }
                    else e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };
            if (radius > 0)
                card.Resize += (s, e) =>
                {
                    if (card.Width <= 0 || card.Height <= 0) return;
                    using (var path = Theme.RoundedExact(new RectangleF(0, 0, card.Width, card.Height), radius))
                    {
                        var old = card.Region;
                        card.Region = new Region(path);
                        old?.Dispose();
                    }
                };
            var header = new DialogHeader(title) { Dock = DockStyle.Top };
            header.Height = header.PreferredHeight;
            if (ShellKind == "library") { header.ShowTitle = false; header.Height = S(48); } // the page's big title says it
            header.CloseClicked += (s, e) => ShowPage(tabPlay);
            body = new Panel
            {
                Dock = DockStyle.Fill, BackColor = Theme.Dialog, AutoScroll = scroll,
                Padding = new Padding(header.TextLeft, S(12), S(44), S(26)),
            };
            var bodyRef = body;
            bodyRef.HandleCreated += (s, e) => DarkScrollbars(bodyRef);
            card.Controls.Add(body);   // fill first, then the header docks above it
            card.Controls.Add(header);
            return card;
        }

        /// <summary>The Mods tab: VISE (the mod loader) and the mod browser.</summary>
        Panel BuildModsCard()
        {
            var card = DarkCard(L.T("Mods"), out var body, scroll: false);
            modsPage = new ModsPage(pkg, () => Package.IsGameDir(gameDirBox.Text.Trim()) ? gameDirBox.Text.Trim() : null, () => game != null, Log) { Dock = DockStyle.Fill };
            modsPage.Changed += (s, e) => FillModList();
            modsPage.UpdatesFound += n =>
            {
                // the Mods tab glows while an installed mod has a newer version; said once on the Play page when found
                tabMods.Glow = n > 0;
                if (n > modUpdatesSaid && currentPage != tabMods)
                    SetStatus(n == 1 ? L.T("A mod you use has an update. Open Mods to get it.") : L.F("{0} mods you use have updates. Open Mods to get them.", n), TabButton.GlowBlue);
                modUpdatesSaid = n;
            };
            // two pages, Mod browser and ReShade: picked here, or from the list the Mods tab shows while the pointer
            // rests on it (clicking the tab opens the mod browser)
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Dialog };
            reshadePage = BuildReShadePage();
            reshadePage.Dock = DockStyle.Fill;
            reshadePage.Visible = false;
            host.Controls.Add(modsPage);
            host.Controls.Add(reshadePage);
            subBrowser = new PillRadio(L.T("Mod browser")) { Checked = true };
            subReShade = new PillRadio("ReShade");
            subBrowser.CheckedChanged += (s, e) => { if (subBrowser.Checked) SetModsSub(0); };
            subReShade.CheckedChanged += (s, e) => { if (subReShade.Checked) SetModsSub(1); };
            var subs = SegmentRowOf(4, new[] { subBrowser, subReShade });
            subs.Margin = new Padding(0);
            var gap = new Panel { Dock = DockStyle.Top, Height = S(12), BackColor = Theme.Dialog };
            body.Controls.Add(host);
            body.Controls.Add(gap);
            body.Controls.Add(subs);
            tabMods.MouseEnter += (s, e) => { if (!HoverMenu.IsOpen) { modsHover.Stop(); modsHover.Start(); } };
            tabMods.MouseLeave += (s, e) => modsHover.Stop();
            modsHover.Tick += (s, e) =>
            {
                modsHover.Stop();
                if (!tabMods.Visible || !tabMods.RectangleToScreen(tabMods.ClientRectangle).Contains(Cursor.Position) || ActiveForm != this) return;
                HoverMenu.Show(tabMods, new[] { L.T("Mod browser"), "ReShade" }, currentPage == tabMods ? modsSub : -1,
                               TabButton.Look == TabButton.TabLook.Rail, i => { if (i < 0) return; SetModsSub(i); ShowPage(tabMods); });
            };
            return card;
        }

        PillRadio subBrowser, subReShade;
        Panel reshadePage;
        int modsSub; // 0 the mod browser, 1 ReShade
        readonly Timer modsHover = new Timer { Interval = 350 };

        /// <summary>Shows the Mods tab's mod browser (0) or its ReShade page (1).</summary>
        void SetModsSub(int i)
        {
            bool changed = modsSub != i;
            modsSub = i;
            var pick = i == 0 ? subBrowser : subReShade;
            if (!pick.Checked) { if (currentPage == tabMods) pick.Checked = true; else pick.Jump(); }
            if (changed)
            {
                SuspendDrawing(modsCard);
                modsPage.Visible = i == 0;
                reshadePage.Visible = i == 1;
                ResumeDrawing(modsCard);
            }
            if (currentPage != tabMods) return;
            if (i == 0) modsPage.Opened(); else ReShadeOpened();
        }

        void SuspendDrawing(Control c) { if (c.IsHandleCreated) SendMessage(c.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero); }
        void ResumeDrawing(Control c)
        {
            if (!c.IsHandleCreated) return;
            SendMessage(c.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }

        /// <summary>The PRs tab: review, back up, and merge larpcity/larp pull requests.</summary>
        Panel BuildPrsCard()
        {
            var card = DarkCard(L.T("PRs"), out var body, scroll: false);
            prsPage = new PrMergePage(pkg, Log, () => game != null, () => darner ? Darner.Repo : LarpRepo) { Dock = DockStyle.Fill };
            body.Controls.Add(prsPage);
            return card;
        }

        /// <summary>The Saves tab: the game's saves, with the picture each keeps.</summary>
        Panel BuildSavesCard()
        {
            var card = DarkCard(L.T("Saves"), out var body, scroll: false);
            savesPage = new SavesPage(pkg, Log, () => game != null, () =>
            {
                if (game != null || playButton.NeedsFolder) return;
                ShowPage(tabPlay);
                Launch();
            }) { Dock = DockStyle.Fill };
            body.Controls.Add(savesPage);
            return card;
        }

        Panel BuildSettingsCard()
        {
            groupHeadings.Clear();
            var card = DarkCard(L.T("Settings"), out var body, scroll: true);
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Theme.Dialog };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.Controls.Add(t);
            void Add(Control c) { t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.Controls.Add(c); }

            // ---- Game
            Add(GroupHeading(L.T("Game"), first: true));
            AddLayerSection(Add);
            Add(SectionLabel(L.T("GAME FOLDER")));
            var dirRow = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0) };
            dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            gameDirBox = new TextBox
            {
                Dock = DockStyle.Fill, BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
                Margin = new Padding(0),
            };
            gameDirBox.Leave += (s, e) => CommitGameDir(gameDirBox.Text, quiet: true);
            gameDirBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitGameDir(gameDirBox.Text, quiet: false); } };
            var browse = Pill(L.T("BROWSE…"));
            browse.Click += (s, e) => BrowseGameDir();
            dirRow.Controls.Add(Field(gameDirBox, browse.Height), 0, 0);
            dirRow.Controls.Add(browse, 1, 0);
            Add(dirRow);
            gameDirStatus = new Label { AutoSize = true, Font = Theme.Body, Margin = new Padding(S(1), S(8), 0, S(8)) };
            Add(gameDirStatus);

            introBox = new BoxCheck(L.T("Play the intro video")) { Margin = new Padding(0, S(6), 0, S(4)) };
            Add(introBox);
            AddSoundSection(Add);

            if (darner) { AddDarnerControls(Add); AddDarnerSection(Add); } // Darner's own controls and tools
            else
            {
                Add(SectionLabel(L.T("CONTROLS")));
                var editControls = Pill(L.T("EDIT CONTROLS"));
                editControls.Click += (s, e) => OpenControlsWindow();
                Add(editControls);
                Add(Note(L.T("Keyboard and mouse keys, mouse sensitivity and controller options (input mode, button prompts, DualSense). The game reads them when it starts.")));
            }
            AddQuitHotkeySection(Add);
            AddTitleStatsSection(Add);
            AddCursorHotkeySection(Add);

            AddModsSection(Add);

            Add(SectionLabel(L.T("SAVES")));
            var saveRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Dock = DockStyle.Top };
            var backupNow = Pill(L.T("BACK UP NOW"));
            backupNow.Click += (s, e) => BackupSavesNow();
            var openBackups = Pill(L.T("OPEN BACKUPS"));
            openBackups.Margin = new Padding(S(12), 0, 0, 0);
            openBackups.Click += (s, e) => OpenFolder(Tools.BackupDir(pkg));
            saveRow.Controls.Add(backupNow);
            saveRow.Controls.Add(openBackups);
            Add(saveRow);
            backupNote = Note(L.T(""));
            Add(backupNote);
            UpdateBackupNote();

            // ---- Graphics
            Add(GroupHeading(L.T("Graphics")));
            fpsSlider = new StopSlider(FpsStops.Select(f => f >= 1000 ? L.T("Unlimited") : f + " fps").ToArray());
            Add(OptionRow(L.Sentence(L.T("FRAME RATE")), fpsSlider));
            Add(Note(L.T("The game is made for 30 and 60 fps. Above 60, it may run too fast in places.")
                     + (darner ? " " + L.T("For Darner, this is F1's FRAME RATE CAP. If you change one, the other changes with it.") : "")));


            // larp's own (its options.ini): made with Darner too, so the settings stay whole, but shown with larp only
            var budgetRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Dock = DockStyle.Top };
            budgetDefault = new BoxCheck(L.T("Game default")) { Margin = new Padding(0, S(4), S(20), 0) };
            budgetMb = new NumericUpDown
            {
                Minimum = 500, Maximum = 9999999, Increment = 250, Value = 2000, Width = S(110),
                BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, S(5), S(8), 0), TextAlign = HorizontalAlignment.Right,
            };
            mbLabel = new Label { Text = "MB", AutoSize = true, ForeColor = Theme.DialogText, Margin = new Padding(0, S(8), 0, 0) };
            budgetDefault.CheckedChanged += (s, e) => UpdateBudgetEnabled();
            budgetRow.Controls.Add(budgetDefault);
            budgetRow.Controls.Add(budgetMb);
            budgetRow.Controls.Add(mbLabel);
            if (!darner)
            {
                Add(SectionLabel(L.T("STREAM BUDGET")));
                Add(budgetRow);
                Add(Note(L.T("Lower it if your card's memory fills up (the VRAM row of the F9 panel). The game's own value is 6236 MB as a Series X and 3977 MB as a Series S. A value at or above that changes nothing.")));
                AddGameGraphics(Add);
            }
            else AddDarnerGraphics(Add);
            Add(SectionLabel(L.T("SHADER CACHE")));
            clearCacheButton = Pill(L.T("CLEAR CACHE"));
            clearCacheButton.Click += (s, e) => ClearShaderCache();
            Add(clearCacheButton);
            cacheNote = Note(L.T("Counting…"));
            Add(cacheNote);
            UpdateCacheNote();
            AddStutterSection(Add);

            AddPcSection(Add);

            // ---- Launcher
            Add(GroupHeading(L.T("Launcher")));
            AddLanguageSection(Add);
            AddDesignSection(Add);
            AddLayoutSection(Add);
            AddDiscordSection(Add);
            Add(SectionLabel(L.T("DESKTOP SHORTCUT")));
            var launcherShortcut = Pill(L.T("CREATE LAUNCHER SHORTCUT"));
            launcherShortcut.Click += (s, e) => MakeShortcut();
            Add(launcherShortcut);
            Add(Note(L.T("Puts Ignition on the desktop. The Grand Theft Auto VI shortcut, which starts the game right away, is in the ⋯ menu next to Play.")));
            Add(SectionLabel(L.T("OPENING ANIMATION")));
            var openGrid = new TableLayoutPanel { ColumnCount = 4, RowCount = 2, Dock = DockStyle.Top, Height = S(46) * 2 + S(10), Margin = new Padding(0, 0, 0, S(6)) };
            for (int c = 0; c < 4; c++) openGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            openGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); openGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            openingPills = new PillRadio[OpeningNames.Length];
            for (int i = 0; i < OpeningNames.Length; i++)
            {
                int style = i;
                var pill = new PillRadio(L.T(OpeningNames[i]), 8.5f) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, i % 4 == 3 ? 0 : S(10), i < 4 ? S(10) : 0) };
                pill.Click += (s, e) =>
                {
                    opening = style;
                    try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["opening"] = OpeningKey(style) }); }
                    catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
                    ReplayOpening(style);
                };
                openingPills[i] = pill;
                openGrid.Controls.Add(pill, i % 4, i / 4);
            }
            var replay = new PillButton("REPLAY", false, 8.5f) { Dock = DockStyle.Fill, Margin = new Padding(0) };
            replay.Click += (s, e) => ReplayOpening(opening);
            openGrid.Controls.Add(replay, 3, 1);
            Add(openGrid);
            Add(Note(L.T("Pick one to play it. Ctrl+1 to Ctrl+7 play them from anywhere.")));


            Add(SectionLabel(L.T("BACKGROUND PICTURE")));
            var bgRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Dock = DockStyle.Top };
            var choose = Pill(L.T("CHOOSE PICTURE…"));
            choose.Click += (s, e) => ChooseBackground();
            var remove = Pill(L.T("USE THE DEFAULT"));
            remove.Margin = new Padding(S(12), 0, 0, 0);
            remove.Click += (s, e) => RemoveBackground();
            bgRow.Controls.Add(choose);
            bgRow.Controls.Add(remove);
            Add(bgRow);
            backgroundStatus = Note(L.T(""));
            Add(backgroundStatus);

            Add(SectionLabel(L.T("VERSION")));
            var versionBox = new BoxCheck(L.T("Show Ignition's version under the logo")) { Margin = new Padding(0, S(6), 0, S(4)), Checked = sidebar.ShowVersion };
            versionBox.CheckedChanged += (s, e) =>
            {
                sidebar.ShowVersion = versionBox.Checked;
                try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["show_version"] = versionBox.Checked ? "1" : "0" }); }
                catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
            };
            Add(versionBox);

            Add(SectionLabel(L.T("UPDATES")));
            githubBox = new BoxCheck(darner ? L.T("Check GitHub for new versions of Darner and Ignition at start") : L.T("Check GitHub for new versions of larp and Ignition at start")) { Margin = new Padding(0, S(6), 0, S(4)) };
            githubBox.Checked = GitHubChecksOn;
            githubBox.CheckedChanged += (s, e) =>
            {
                try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["github_updates"] = githubBox.Checked ? "1" : "0" }); }
                catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
            };
            Add(githubBox);
            var checkNow = Pill(L.T("CHECK NOW"));
            checkNow.Click += (s, e) => StartGitHubCheck(manual: true);
            Add(checkNow);
            githubNote = Note(darner ? L.T("Ignition checks the release pages of Darner and Ignition on GitHub. It asks you before it installs anything.")
                                     : L.T("Ignition checks the release pages of larp and Ignition on GitHub. It asks you before it installs anything."));
            Add(githubNote);

            if (!darner) AddLarpBuildSection(Add);


            // ---- About
            Add(GroupHeading(L.T("About")));
            Add(SectionLabel(L.T("BUILD")));
            buildNote = Note(darner ? Darner.Describe(pkg) : BuildText(pkg.BuildInfo()));
            Add(buildNote);
            Add(Note(darner ? L.F("Ignition {0}. Ignition finds new versions of Darner and Ignition on GitHub (see Updates above).", GitHub.IgnitionVersionText)
                            : L.F("Ignition {0}. Ignition finds new versions of larp and Ignition on GitHub (see Updates above). It also finds a larp zip you put next to Ignition.exe, and asks before installing it.", GitHub.IgnitionVersionText)));
            Add(SectionLabel(L.T("FONT")));
            Add(Note(Theme.FontSource + ". Put .ttf files in assets\\fonts to change it."));
            Add(SectionLabel(L.T("DISCLAIMER")));
            Add(Note(Disclaimer));
            MakeSectionsCollapsible(t);
            AddSectionNav(card, body, groupHeadings.ToList()); // classic too: its own pills
            return card;
        }

        /// <summary>Each small section of Settings (Textures, Shadows, Sound…) folds away under its title: a click on the
        /// title hides what follows it, down to the next title. Which are folded is kept in launcher.ini.</summary>
        void MakeSectionsCollapsible(TableLayoutPanel t)
        {
            var folded = new HashSet<string>(
                (Package.ReadIni(pkg.LauncherIni).TryGetValue("settings_collapsed", out string v) ? v : "").Split('|').Where(x => x.Length > 0));
            var groups = new List<(SectionHead Head, List<Control> Members)>();
            foreach (Control c in t.Controls)
            {
                if (c is SectionHead h) groups.Add((h, new List<Control>()));
                else if (c is GroupTitle) groups.Add((null, null));
                else if (groups.Count > 0 && groups[groups.Count - 1].Head != null) groups[groups.Count - 1].Members.Add(c);
            }
            void Remember()
            {
                var now = groups.Where(g => g.Head != null && g.Head.Collapsed).Select(g => g.Head.Text).Distinct();
                try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["settings_collapsed"] = string.Join("|", now) }); }
                catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
            }
            foreach (var (head, members) in groups)
            {
                if (head == null || members.Count == 0) continue;
                // what each piece would show unfolded: other code shows and hides some of them (a note that only
                // applies sometimes), also while the section is folded
                var want = new Dictionary<Control, bool>();
                bool self = false;
                void Fold(bool fold)
                {
                    head.Collapsed = fold;
                    self = true;
                    t.SuspendLayout();
                    foreach (var m in members)
                    {
                        if (fold) { want[m] = OwnVisible(m); m.Visible = false; }
                        else m.Visible = !want.TryGetValue(m, out bool w) || w;
                    }
                    t.ResumeLayout();
                    self = false;
                }
                foreach (var m in members)
                {
                    var piece = m;
                    piece.VisibleChanged += (s, e) =>
                    {
                        if (self || !head.Collapsed) return;
                        bool own = OwnVisible(piece);
                        want[piece] = own;
                        if (own) { self = true; piece.Visible = false; self = false; }
                    };
                }
                head.Collapsible = true;
                head.Click += (s, e) => { Fold(!head.Collapsed); Remember(); };
                if (folded.Contains(head.Text)) Fold(true);
            }
        }

        static readonly System.Reflection.MethodInfo GetStateMethod =
            typeof(Control).GetMethod("GetState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(int) }, null);

        /// <summary>A control's own Visible, whatever its parents' (Visible reads false while the card is hidden).</summary>
        static bool OwnVisible(Control c)
        {
            try { if (GetStateMethod != null) return (bool)GetStateMethod.Invoke(c, new object[] { 0x2 }); } catch { }
            return c.Visible;
        }

        /// <summary>A small section's title in Settings; where it can fold, an arrow after the words says which way.</summary>
        sealed class SectionHead : Label
        {
            bool collapsible, collapsed, hover;
            public bool Collapsible { get => collapsible; set { collapsible = value; Cursor = value ? Cursors.Hand : Cursors.Default; Padding = new Padding(0, 0, value ? (int)(20 * DeviceDpi / 96f) : 0, 0); Invalidate(); } }
            public bool Collapsed { get => collapsed; set { collapsed = value; Invalidate(); } }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var keep = ForeColor;
                if (collapsible && hover) ForeColor = Theme.Heading;
                base.OnPaint(e);
                ForeColor = keep;
                if (!collapsible) return;
                float k = DeviceDpi / 96f;
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int tw = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                float cx = tw + 12 * k, cy = Height / 2f, a = 3.2f * k;
                using (var pen = new Pen(hover ? Theme.Heading : Theme.Label, 1.4f * k))
                {
                    if (collapsed) { g.DrawLine(pen, cx - a / 2, cy - a, cx + a / 2, cy); g.DrawLine(pen, cx + a / 2, cy, cx - a / 2, cy + a); }
                    else { g.DrawLine(pen, cx - a, cy - a / 2, cx, cy + a / 2); g.DrawLine(pen, cx, cy + a / 2, cx + a, cy - a / 2); }
                }
            }
        }

        /// <summary>Settings > Launcher > larp build: which of larp's builds updates take, and where larp comes from.</summary>
        void AddLarpBuildSection(Action<Control> Add)
        {
            Add(SectionLabel(L.T("LARP BUILD")));
            var buildAuto = new PillRadio(L.T("AUTO")); var buildNvidia = new PillRadio(L.T("NVIDIA")); var buildAmd = new PillRadio(L.T("AMD"));
            string choice = LarpBuildChoice;
            (choice == "nvidia" ? buildNvidia : choice == "amd" ? buildAmd : buildAuto).Checked = true;
            void PickBuild(string value)
            {
                try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["larp_build"] = value }); }
                catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
                UpdateBuildNote();
            }
            buildAuto.CheckedChanged += (s, e) => { if (buildAuto.Checked) PickBuild("auto"); };
            buildNvidia.CheckedChanged += (s, e) => { if (buildNvidia.Checked) PickBuild("nvidia"); };
            buildAmd.CheckedChanged += (s, e) => { if (buildAmd.Checked) PickBuild("amd"); };
            Add(SegmentRow(buildAuto, buildNvidia, buildAmd));
            buildChoiceNote = Note(L.T(""));
            Add(buildChoiceNote);
            UpdateBuildNote();
            // where larp comes from is set under Translation layer > Custom
        }

        const string Disclaimer =
            "Ignition is an unofficial, fan-made launcher. It is not affiliated with, endorsed, sponsored "
            + "or approved by Rockstar Games, Take-Two Interactive or Microsoft. Grand Theft Auto, its names, logos and "
            + "artwork, Xbox and all other trademarks and copyrighted material belong to their respective owners and "
            + "are used here only to identify the game. The launcher does not include the game: it needs your own copy. "
            + "Ignition is only a front end, made separately: its author made the launcher and nothing else, and is "
            + "not affiliated with the makers of larp, Darner, their translation layers or any other tools and components it "
            + "starts. Those belong to their respective authors. The larp it installs by default ("
            + GitHub.DefaultLarpRepo + ") is a community version of larp, not the original. Darner is downloaded from its "
            + "GitHub releases (" + Darner.Repo + ").";

        /// <summary>The designs with their own arrangement list the Settings groups (a row of pills or filters, or a
        /// column beside the body); a click scrolls to the group, and the one in view is marked.</summary>
        void AddSectionNav(Panel card, Panel body, List<Control> heads)
        {
            if (heads.Count < 2) return;
            var nav = new SectionNav(ShellKind, heads.Select(h => h.Text).ToArray());
            if (nav.Vertical)
            {
                nav.Dock = DockStyle.Left; nav.Width = S(196);
                body.Padding = new Padding(S(36), body.Padding.Top + S(8), body.Padding.Right, body.Padding.Bottom);
            }
            else { nav.Dock = DockStyle.Top; nav.Height = S(ShellKind == "classic" ? 62 : 54); nav.Inset = body.Padding.Left - S(ShellKind == "classic" ? 0 : 10); }
            card.Controls.Add(nav);
            card.Controls.SetChildIndex(nav, 1); // docked after the header, before the body
            int Y(Control h)
            {
                int y = 0;
                for (var c = h; c != null && c != body; c = c.Parent) y += c.Top;
                return y - body.AutoScrollPosition.Y - body.Padding.Top;
            }
            nav.Picked += i =>
            {
                body.AutoScrollPosition = new Point(0, Math.Max(0, Y(heads[i]) - (i == 0 ? S(20) : 0)));
                nav.Current = i;
            };
            var watch = new Timer { Interval = 150 };
            watch.Tick += (s, e) =>
            {
                if (!card.Visible) return;
                int top = -body.AutoScrollPosition.Y, at = 0;
                for (int i = 0; i < heads.Count; i++) if (Y(heads[i]) <= top + S(80)) at = i;
                if (body.DisplayRectangle.Height - body.ClientSize.Height - top <= S(4) && top > 0) at = heads.Count - 1;
                nav.Current = at;
            };
            watch.Start();
            card.Disposed += (s, e) => watch.Dispose();
        }

        Panel BuildLogCard()
        {
            var card = DarkCard("Log", out var body, scroll: false);
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
                Dock = DockStyle.Fill, BackColor = Theme.LogBack, ForeColor = Theme.LogText,
                Font = Theme.Mono, BorderStyle = BorderStyle.None,
            };
            logBox.HandleCreated += (s, e) => DarkScrollbars(logBox);
            var footer = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, S(14), 0, S(4)), BackColor = Theme.Dialog };
            footer.Controls.Add(Link(L.T("Copy bug report"), CopyBugReport));
            footer.Controls.Add(Link(L.T("Open play.log"), () => OpenPath(pkg.LogFile)));
            footer.Controls.Add(Link(L.T("Saves (data)"), () => OpenFolder(pkg.DataDir)));
            footer.Controls.Add(Link(L.T("Package folder"), () => OpenFolder(pkg.Root)));
            footer.Controls.Add(Link(L.T("options.ini"), () => OpenPath(pkg.OptionsIni)));
            footer.Controls.Add(Link(L.T("README"), () => OpenPath(pkg.ReadmeFile)));
            body.Controls.Add(logBox);
            body.Controls.Add(footer);
            if (Shelled)
            {
                // the links over the log (a row), or in a column beside it (dashboard)
                if (ShellKind == "dashboard")
                {
                    footer.Dock = DockStyle.Left; footer.FlowDirection = FlowDirection.TopDown; footer.WrapContents = false;
                    footer.Padding = new Padding(0, S(2), S(28), 0);
                    foreach (Control c in footer.Controls) c.Margin = new Padding(0, 0, 0, S(12));
                }
                else { footer.Dock = DockStyle.Top; footer.Padding = new Padding(0, S(2), 0, S(16)); }
                body.Controls.SetChildIndex(logBox, 0);
            }
            return card;
        }

        static string ShortBuild(string build)
        {
            // "larp.exe built 2026-12-05 05:57:42; checkout at commit 57b0877 ..." -> "build 2026-12-05 05:57 · 57b0877"
            var date = Regex.Match(build ?? "", @"built (\d{4}-\d\d-\d\d \d\d:\d\d)");
            var commit = Regex.Match(build ?? "", @"commit ([0-9a-f]{6,})");
            if (!date.Success) return build ?? "";
            return "build " + date.Groups[1].Value + (commit.Success ? "\n" + commit.Groups[1].Value : "");
        }

        /// <summary>A group's title on the Settings card (Game, Performance …), with a line above all but the first.</summary>
        Control GroupHeading(string text, bool first = false)
        {
            var c = new GroupTitle(text, first)
            {
                Dock = DockStyle.Top, Height = first ? S(Shelled ? 40 : 34) : S(Shelled ? 74 : 64), Margin = new Padding(0, 0, 0, S(2)),
            };
            groupHeadings.Add(c);
            return c;
        }

        /// <summary>The group titles of the card being built (the Settings card's, for its section list).</summary>
        readonly List<Control> groupHeadings = new List<Control>();

        sealed class GroupTitle : Control
        {
            static readonly Font TitleFont = Theme.Pick("Display Medium", 15f);
            static Font lookFont;
            // showcase: a bold title in the text's family; dashboard and library: the design's display face
            static Font LookFont => lookFont ?? (lookFont = Design.Current.Shell == "showcase" ? Theme.Pick("Display Bold", 16f) : Theme.Display(Design.Current.Shell == "library" ? 21f : 19f));
            readonly bool first;

            public GroupTitle(string text, bool first)
            {
                Text = text; this.first = first;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = Theme.Dialog;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                float k = DeviceDpi / 96f;
                var g = e.Graphics;
                string look = Design.Current.Shell;
                if (look == "classic")
                {
                    if (!first)
                        using (var pen = new Pen(Theme.DialogLine, Math.Max(1f, k)))
                            g.DrawLine(pen, 0, k * 14, Width, k * 14);
                    var size = TextRenderer.MeasureText(g, Text, TitleFont, Size, TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, Text, TitleFont, new Point(0, Height - size.Height - (int)(k * 2)), Theme.Heading, TextFormatFlags.NoPadding);
                    return;
                }
                var f = Theme.Z(LookFont);
                var ts = TextRenderer.MeasureText(g, Text, f, Size.Empty, TextFormatFlags.NoPadding);
                int y = Height - ts.Height - (int)(k * 6);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                switch (look)
                {
                    case "showcase": // an accent dot before the title
                    {
                        float d = 8 * k;
                        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, 0, y + ts.Height / 2f - d / 2, d, d);
                        TextRenderer.DrawText(g, Text, f, new Point((int)(16 * k), y), Theme.Heading, TextFormatFlags.NoPadding);
                        break;
                    }
                    case "dashboard": // the title, then a line running on to the right edge
                        TextRenderer.DrawText(g, Text, f, new Point(0, y), Theme.Heading, TextFormatFlags.NoPadding);
                        using (var pen = new Pen(Theme.DialogLine, Math.Max(1f, k)))
                            g.DrawLine(pen, ts.Width + 14 * k, y + ts.Height / 2f + k, Width, y + ts.Height / 2f + k);
                        break;
                    default: // library: the title over a short accent stroke
                        y -= (int)(6 * k);
                        TextRenderer.DrawText(g, Text, f, new Point(0, y), Theme.Heading, TextFormatFlags.NoPadding);
                        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 0, y + ts.Height + 3 * k, 24 * k, 3 * k);
                        break;
                }
            }
        }

        Label SectionLabel(string text) => new SectionHead
        {
            Text = Theme.Case(text), Font = Theme.Section, ForeColor = Theme.Label, AutoSize = true, UseMnemonic = false, Margin = new Padding(S(1), S(14), 0, S(8)),
        };

        Label Note(string text) => new Label
        {
            Text = text, Font = Theme.Body, ForeColor = Theme.DialogText, AutoSize = true, UseMnemonic = false,
            MaximumSize = new Size(S(660), 0), Margin = new Padding(S(1), S(8), 0, S(8)),
        };

        PillButton Pill(string text)
        {
            var b = new PillButton(text, false, 9.75f) { Margin = new Padding(0) };
            b.Size = new Size(b.TextWidth + S(52), S(44));
            // its own size as the least: a table it sits in squeezes it to the column while the card is narrow (Classic's
            // hidden cards, when the window grows), and Scale grows the least with it
            b.MinimumSize = b.Size;
            return b;
        }

        /// <summary>A text box in a dark rounded field with a grey outline, as tall as the buttons beside it.</summary>
        Control Field(TextBox box, int height)
        {
            var p = new Panel { Dock = DockStyle.Fill, Height = height, BackColor = Theme.Dialog, Margin = new Padding(0, 0, S(12), 0) };
            p.Padding = new Padding(S(18), 0, S(18), 0);
            box.Dock = DockStyle.None;
            box.BackColor = Theme.Field;
            box.ForeColor = Theme.FieldText;
            p.Controls.Add(box);
            void Place() { box.Width = p.ClientSize.Width - p.Padding.Horizontal; box.Location = new Point(p.Padding.Left, (p.Height - box.Height) / 2); }
            p.Resize += (s, e) => Place();
            box.FontChanged += (s, e) => Place();
            p.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var r = new RectangleF(1, 1, p.Width - 3, p.Height - 3);
                using (var path = Theme.Rounded(r, r.Height / 2))
                {
                    using (var b = new SolidBrush(Theme.Field)) g.FillPath(b, path);
                    using (var pen = new Pen(box.Focused ? Theme.FieldLineFocus : Theme.DialogLine, 1.2f)) g.DrawPath(pen, path);
                }
            };
            box.GotFocus += (s, e) => p.Invalidate();
            box.LostFocus += (s, e) => p.Invalidate();
            return p;
        }

        TableLayoutPanel SegmentRow(params PillRadio[] buttons) => SegmentRowOf(buttons.Length, buttons);

        /// <summary>A row of <paramref name="columns"/> equal places, the pills in the first of them (a second row of
        /// fewer pills lines up with the row above).</summary>
        TableLayoutPanel SegmentRowOf(int columns, PillRadio[] buttons)
        {
            var p = new TableLayoutPanel { ColumnCount = columns, RowCount = 1, Dock = DockStyle.Top, Height = S(46), Margin = new Padding(0, 0, 0, S(6)) };
            for (int c = 0; c < columns; c++) p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].Dock = DockStyle.Fill;
                buttons[i].Margin = new Padding(0, 0, i == columns - 1 ? 0 : S(12), 0);
                p.Controls.Add(buttons[i], i, 0);
            }
            p.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return p;
        }

        LinkLabel Link(string text, Action onClick)
        {
            var l = new LinkLabel
            {
                Text = text, AutoSize = true, Font = Theme.Small, LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent,
                VisitedLinkColor = Theme.Muted, LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 0, S(16), 0),
            };
            l.LinkClicked += (s, e) => onClick();
            return l;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Dark title bar on Windows 10 20H1+ and 11.
            int on = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref on, sizeof(int));
            Native.RoundCorners(Handle);
            if (Icon != null)
            {
                bigIcon = bigIcon ?? new Icon(Icon, SystemInformation.IconSize);
                smallIcon = smallIcon ?? new Icon(Icon, SystemInformation.SmallIconSize);
                Native.ClassIcon(Handle, bigIcon, smallIcon);
            }
            Native.SetTaskbarIdentity(Handle, "Ignition", TaskbarIconFile(), Application.ExecutablePath);
        }

        /// <summary>The launcher's icon as a file of its own (assets\launcher.ico), for the taskbar: a path it has
        /// never seen, so nothing old is cached for it. Written from the copy inside the exe when missing or changed.</summary>
        string TaskbarIconFile()
        {
            try
            {
                byte[] ico;
                using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("icon.ico"))
                using (var ms = new MemoryStream()) { if (s == null) return null; s.CopyTo(ms); ico = ms.ToArray(); }
                string path = Path.Combine(pkg.AssetsDir, "launcher.ico");
                if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(ico))
                {
                    Directory.CreateDirectory(pkg.AssetsDir);
                    File.WriteAllBytes(path, ico);
                }
                return path + ",0";
            }
            catch { return null; }
        }

        Icon bigIcon, smallIcon; // kept alive: the window class holds their handles

        /// <summary>Windows 10/11's dark scroll bars on a control (light ones in a light design).</summary>
        static void DarkScrollbars(Control c)
        {
            try { SetWindowTheme(c.Handle, Theme.Light ? "Explorer" : "DarkMode_Explorer", null); } catch { }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // ---------------------------------------------------------------- settings

        void LoadSettings()
        {
            string dir = pkg.ReadGameDir();
            gameDirBox.Text = dir;
            ShowGameDirStatus(dir);

            Dictionary<string, string> opt;
            try { opt = Package.ReadIni(pkg.OptionsIni); }
            catch (Exception ex) { opt = new Dictionary<string, string>(); Log("options.ini: " + ex.Message); }
            opt.TryGetValue("frame_rate", out string fps);
            int want = int.TryParse(fps, out int fv) && fv > 0 ? fv : 60;
            int best = 0;
            for (int i = 1; i < FpsStops.Length; i++) if (Math.Abs(FpsStops[i] - want) < Math.Abs(FpsStops[best] - want)) best = i;
            fpsSlider.Index = best;

            opt.TryGetValue("stream_budget", out string budget);
            if (int.TryParse(budget, out int mb) && mb > 0)
            {
                budgetMb.Value = Math.Max(budgetMb.Minimum, Math.Min(budgetMb.Maximum, mb));
                budgetDefault.Checked = false;
            }
            else budgetDefault.Checked = true;
            UpdateBudgetEnabled();

            var mine = Package.ReadIni(pkg.LauncherIni);
            SetConsole(mine.TryGetValue("console", out string c) && c.Equals("series-s", StringComparison.OrdinalIgnoreCase));
            introBox.Checked = mine.TryGetValue("intro", out string introValue) && introValue == "1";
            if (darner)
            {
                // Darner's settings file decides where it has a value: what F1 saved shows here
                try { SyncDarnerChoices(write: false); }
                catch (Exception ex) { Log("Darner's settings file: " + ex.Message); }
            }
            opening = OpeningFromKey(mine.TryGetValue("opening", out string op) ? op : null);
            if (openingPills != null) openingPills[opening].Checked = true;

            fpsSlider.Changed += (s, e) => UpdateHeroText();
            budgetDefault.CheckedChanged += (s, e) => UpdateHeroText();
            budgetMb.ValueChanged += (s, e) => UpdateHeroText();
            introBox.CheckedChanged += (s, e) => UpdateHeroText();
            heroStatus.Text = ReadyText();
            UpdateHeroText();
        }

        void SaveSettings()
        {
            Package.WriteIni(pkg.OptionsIni, new Dictionary<string, string>
            {
                ["frame_rate"] = FrameRate,
                ["stream_budget"] = StreamBudget,
            });
            Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string>
            {
                ["console"] = seriesS ? "series-s" : "series-x",
                ["intro"] = introBox.Checked ? "1" : "0",
                ["opening"] = OpeningKey(opening),
            });
        }

        string FrameRate => FpsStops[fpsSlider.Index].ToString();
        /// <summary>The frame rate as shown: a number, or ∞ when unlimited.</summary>
        string FpsShown => FpsStops[fpsSlider.Index] >= 1000 ? "∞" : FrameRate;
        string StreamBudget => budgetDefault.Checked ? "default" : ((int)budgetMb.Value).ToString();

        void UpdateBudgetEnabled()
        {
            budgetMb.Enabled = !budgetDefault.Checked && game == null;
            mbLabel.ForeColor = budgetDefault.Checked ? Theme.Muted : Theme.Text;
        }

        void SetConsole(bool s)
        {
            if (game != null) return;
            seriesS = s;
            consoleBox.SelectedIndex = s ? 1 : 0;
            if (consoleSwitch != null) consoleSwitch.Index = consoleBox.SelectedIndex; // the showcase's pills (setting the box doesn't tell them)
            UpdateHeroText();
            DarnerConsoleChanged();
        }

        /// <summary>The line under the title: what Play will start.</summary>
        void UpdateHeroText()
        {
            if (heroSub == null || fpsSlider == null) return;
            // with larp the stream budget; with Darner (which has none here) the layer, so it is clear what Play starts
            string budgetText = darner ? "Darner" : budgetDefault.Checked ? L.T("default budget") : L.F("{0} MB budget", StreamBudget);
            heroSub.Text = L.F("{0} fps", FpsShown) + "  ·  " + budgetText +
                           (introBox.Checked ? "  ·  " + L.T("intro") : "");
            if (!Shelled) tileSettings.Title = L.T("Settings") + ": " + L.F("{0} fps", FpsShown) + ", " + budgetText + (introBox.Checked ? ", " + L.T("intro") : "");
            string dir = gameDirBox.Text.Trim();
            heroFolder.Text = Package.IsGameDir(dir) ? L.F("Game: {0}", dir) : L.F("No game folder yet. Choose the one that holds {0}.", Package.GameExeName);
            heroFolder.ForeColor = Package.IsGameDir(dir) ? Theme.OnPictureMuted : Theme.PictureBad;
            playButton.NeedsFolder = !Package.IsGameDir(dir);
            UpdateShellState();
            LayoutHero();
        }

        void BrowseGameDir()
        {
            using (var dlg = new FolderBrowserDialog
            {
                Description = L.F("The game's folder: the one with {0}", Package.GameExeName),
                ShowNewFolderButton = false,
            })
            {
                string current = gameDirBox.Text.Trim().Trim('"');
                if (Directory.Exists(current)) dlg.SelectedPath = current;
                if (dlg.ShowDialog(this) == DialogResult.OK) CommitGameDir(dlg.SelectedPath, quiet: false);
            }
        }

        /// <summary>Saves the folder to game-dir.txt when it holds the game; shows whether it does.</summary>
        bool CommitGameDir(string dir, bool quiet)
        {
            dir = (dir ?? "").Trim().Trim('"');
            gameDirBox.Text = dir;
            ShowGameDirStatus(dir);
            UpdateHeroText();
            if (!Package.IsGameDir(dir))
            {
                if (!quiet && dir.Length > 0)
                    Dialog.Show(this, L.T("Game folder"), "There is no " + Package.GameExeName + " in\n" + dir + "\n\nPick the folder that holds it.");
                return false;
            }
            dir = Path.GetFullPath(dir);
            gameDirBox.Text = dir;
            if (!string.Equals(pkg.ReadGameDir(), dir, StringComparison.OrdinalIgnoreCase))
            {
                try { pkg.WriteGameDir(dir); }
                catch (Exception ex) { Dialog.Show(this, L.T("Error"), "Couldn't save game-dir.txt.\n\n" + ex.Message); return false; }
            }
            UpdateHeroText();
            return true;
        }

        void ShowGameDirStatus(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                gameDirStatus.Text = L.F("Pick the folder that holds {0}.", Package.GameExeName);
                gameDirStatus.ForeColor = Theme.Muted;
            }
            else if (Package.IsGameDir(dir))
            {
                gameDirStatus.Text = "✓  " + L.F("{0} found", Package.GameExeName);
                gameDirStatus.ForeColor = Theme.Good;
            }
            else
            {
                gameDirStatus.Text = "✗  " + L.F("No {0} in this folder", Package.GameExeName);
                gameDirStatus.ForeColor = Theme.Bad;
            }
        }

        // ---------------------------------------------------------------- background picture

        // The first picture, read and decoded on another thread while the window is built (it took a quarter of a
        // second, before the window could show): the slideshow's first pick, or background.jpg.
        System.Threading.Tasks.Task<KeyValuePair<string, Image>> preload;

        void PreloadBackground()
        {
            var slides = pkg.SlideshowFiles();
            string file = slides.Length > 0 ? slides[new Random().Next(slides.Length)] : pkg.BackgroundFile;
            if (file != null) preload = System.Threading.Tasks.Task.Run(() => new KeyValuePair<string, Image>(file, Theme.LoadImage(file)));
        }

        /// <summary>The preloaded picture if it is <paramref name="file"/> (once); otherwise it is let go.</summary>
        bool TakePreloaded(string file, out Image img)
        {
            img = null;
            var p = preload;
            preload = null;
            if (p == null) return false;
            KeyValuePair<string, Image> r;
            try { r = p.Result; } catch { return false; }
            if (r.Key == file) { img = r.Value; return true; }
            r.Value?.Dispose();
            return false;
        }

        void LoadBackground()
        {
            var slides = pkg.SlideshowFiles();
            if (slides.Length > 0)
            {
                string first = preload?.Result.Key;
                if (first != null && Array.IndexOf(slides, first) >= 0 && TakePreloaded(first, out Image firstImg))
                    hero.SetSlideshow(slides, first, firstImg);
                else { TakePreloaded(null, out _); hero.SetSlideshow(slides); }
                backgroundStatus.Text = slides.Length == 1
                    ? L.T("Showing the one picture in the backgrounds folder.")
                    : L.F("A slideshow of the {0} pictures in the backgrounds folder. Ignition picks a new one at random every 15 seconds. Empty that folder to use the picture below instead.", slides.Length);
                LoadTilePictures();
                return;
            }
            string file = pkg.BackgroundFile;
            if (!TakePreloaded(file, out Image img) || file == null) img = Theme.LoadImage(file);
            hero.SetPicture(img);
            LoadTilePictures();
            backgroundStatus.Text = img != null
                ? L.F("Showing {0} from the package's folder.", Path.GetFileName(file))
                : file != null ? L.F("{0} could not be read; showing the default.", Path.GetFileName(file))
                : L.T("Showing the default picture. Pick any picture you like (a wide one, 1920×1080 or larger, looks best). Ignition copies it into the package's folder as background.jpg or .png.");
        }

        void ChooseBackground()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = L.T("Background picture"),
                Filter = "Pictures (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp",
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (Theme.LoadImage(dlg.FileName) is Image test) test.Dispose();
                else { Dialog.Show(this, L.T("Background"), L.T("Ignition can't read that file as a picture. Pick a .jpg, .png or .bmp.")); return; }
                try { pkg.SetBackground(dlg.FileName); }
                catch (Exception ex) { Dialog.Show(this, L.T("Error"), "Couldn't copy the picture.\n\n" + ex.Message); return; }
                LoadBackground();
            }
        }

        void RemoveBackground()
        {
            try { pkg.RemoveBackground(); }
            catch (Exception ex) { Dialog.Show(this, L.T("Error"), "Couldn't remove the picture.\n\n" + ex.Message); }
            LoadBackground();
        }

        // ---------------------------------------------------------------- running the game

        void Launch(bool preload = false)
        {
            if (!CommitGameDir(gameDirBox.Text, quiet: false))
            {
                ShowPage(tabSettings);
                if (string.IsNullOrWhiteSpace(gameDirBox.Text)) BrowseGameDir();
                return;
            }
            if (darner && preload) return; // Darner prepares its shaders itself, at the first start of each version
            if (!File.Exists(pkg.LayerExe))
            {
                if (darner) OfferDarnerInstall(missing: true);
                else Dialog.Show(this, L.T("Error"), L.T("bin\\larp.exe is missing. Unzip the package again."));
                return;
            }
            if (updating)
            {
                SetStatus(L.T("Ignition is installing an update. Play when it's done."), Theme.PictureWarn);
                return;
            }
            if (modsPage.Busy)
            {
                // VISE or a mod is being put in: starting now would load half of it
                SetStatus(L.T("Ignition is installing a mod or VISE. Play when it's done."), Theme.PictureWarn);
                return;
            }
            if (reshadeBusy)
            {
                SetStatus(L.T("Ignition is setting up ReShade. Play when it's done."), Theme.PictureWarn);
                return;
            }
            try { SaveSettings(); }
            catch (Exception ex) { Log("could not save settings: " + ex.Message); }
            try { new ModInstaller(pkg, () => null).RefreshBundled(); }
            catch (Exception ex) { Log("could not update the files Ignition gives mods: " + ex.Message); }

            string title = Path.Combine(gameDirBox.Text, Package.GameExeName);
            string budget = StreamBudget;
            string darnerNote = null;
            ProcessStartInfo psi;
            if (darner)
            {
                // Darner reads Ignition's choices from its settings file (a value saved there wins over the command line)
                try { darnerNote = SyncDarnerChoices(write: true); }
                catch (Exception ex) { darnerNote = "could not write Darner's settings file (" + ex.Message + "): its own saved choices apply"; }
                psi = DarnerStart(title);
            }
            else
            {
                // The same command line as bin\launch.ps1.
                var args = new List<string> { "run", Quote(title), "--execute" };
                if (seriesS) args.AddRange(new[] { "--console", "series-s" });
                if (budget != "default") args.AddRange(new[] { "--stream-budget", budget });
                args.Add("--");
                if (!introBox.Checked) args.Add("-skipToIIS");

                // larp.exe carries the game's name and logo, for Task Manager and the taskbar
                if (!ExeIdentity.Has(pkg.LarpExe))
                {
                    string why = ExeIdentity.Ensure(pkg.LarpExe, Tools.GameIcon(Package.Asset(pkg.Root, "logos", "symbol_logo.png")));
                    Log(why == null ? "larp.exe now shows as " + ExeIdentity.Description + ", with the game's logo" : "couldn't give larp.exe the game's name and logo: " + why);
                }

                psi = new ProcessStartInfo(pkg.LarpExe, string.Join(" ", args))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = pkg.Root,
                };
                // Only these switches: none taken over from the environment the launcher runs in.
                foreach (string k in psi.EnvironmentVariables.Keys.Cast<string>().ToList())
                    if (k.StartsWith("LARP_", StringComparison.OrdinalIgnoreCase)) psi.EnvironmentVariables.Remove(k);
                psi.EnvironmentVariables["LARP_CACHE_DIR"] = pkg.CacheDir;
                psi.EnvironmentVariables["LARP_DATA_DIR"] = pkg.DataDir;
                psi.EnvironmentVariables["LARP_FRAME_RATE"] = FrameRate;
                psi.EnvironmentVariables["LARP_DLSS_PATH"] = Path.Combine(pkg.Bin, "dlss");
                psi.EnvironmentVariables["LARP_FSR_PATH"] = Path.Combine(pkg.Bin, "fsr");
                // the intro, said both ways, so no default of larp's decides it (crates/larp-hle/src/modules/bink.rs)
                psi.EnvironmentVariables["LARP_SKIP_INTRO"] = introBox.Checked ? "0" : "1";
                psi.EnvironmentVariables["LARP_SKIP_BINK"] = "0";
                AddExtraEnvironment(psi);
                if (preload) psi.EnvironmentVariables["LARP_PRELOAD"] = "1"; // compiles the cache's pipelines, then ends
            }
            preloading = preload;

            try
            {
                if (!darner)
                {
                    Directory.CreateDirectory(pkg.CacheDir);
                    Directory.CreateDirectory(pkg.DataDir);
                }
                Directory.CreateDirectory(pkg.LogsDir);
                logWriter = new StreamWriter(pkg.LogFile, false, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                Dialog.Show(this, L.T("Error"), "Couldn't open logs\\play.log.\n\n" + ex.Message);
                return;
            }

            logBox.Clear();
            Log("game: " + title + ", as an Xbox Series " + (seriesS ? "S" : "X"));
            if (darner)
            {
                Log("layer: " + Darner.Describe(pkg) + ", " + pkg.DarnerExe);
                Log("options: " + FrameRate + " frames a second" + (introBox.Checked ? "" : ", no intro video") + "; Darner's settings: " + Darner.SettingsFile());
                if (darnerNote != null) Log(darnerNote);
            }
            else Log("options: " + FrameRate + " frames a second, stream budget " + budget + (introBox.Checked ? ", intro video plays" : ", no intro video (-skipToIIS, LARP_SKIP_INTRO=1)"));
            Log("log:  " + pkg.LogFile);

            if (!preload && Package.ReadIni(pkg.LauncherIni).TryGetValue("no_mods", out string nm) && nm == "1")
                try { var held = ModsHold.Hold(pkg); if (held.Count > 0) Log("without mods: " + string.Join(", ", held) + " held back until the game ends"); }
                catch (Exception ex) { Log("without mods: " + ex.Message); }
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (s, e) => { if (e.Data != null) GameLine(e.Data); };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) GameLine(e.Data); };
            p.Exited += (s, e) =>
            {
                p.WaitForExit(); // until both output streams are read to their end
                int code = p.ExitCode;
                lock (logLock) { logWriter?.Dispose(); logWriter = null; }
                BeginInvoke((Action)(() => OnGameExited(code)));
            };
            try
            {
                p.Start();
            }
            catch (Exception ex)
            {
                lock (logLock) { logWriter?.Dispose(); logWriter = null; }
                Log("could not start " + pkg.LayerExe + ": " + ex.Message);
                SetStatus(L.T("Could not start the game. See the Log tab."), Theme.Bad);
                return;
            }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            game = p;
            WatchQuitKeys();
            if (!preload) WatchGameWindow(p);
            gameStarted = preload ? (DateTime?)null : DateTime.Now; // a shader run isn't play time
            if (!preload) StartShaderWatch();
            stoppedByUser = false;
            SetRunning(true);
            UpdatePlaytime();
            UpdatePresence();
            if (preload) { presenceDoing = L.T("Preparing shaders"); UpdatePresence(); SetStatus(L.T("Preparing shaders. larp closes on its own when they're done."), Theme.Good); return; }
            if (GitHubChecksOn) modsPage.Scan(false);
        }

        /// <summary>darner.exe play, as Darner's own launcher starts it: in its folder, its output into play.log. Its own
        /// settings, saves and logs are in its own folder (Darner.Home).</summary>
        ProcessStartInfo DarnerStart(string title)
        {
            var psi = new ProcessStartInfo(pkg.DarnerExe, "play " + Quote(title))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = pkg.DarnerDir,
            };
            // what only a restart from F1 carries: a start from Ignition is a first start
            foreach (string k in new[] { "DARNER_MENU_PLAY", "DARNER_MENU_EXE", "DARNER_MENU_CWD", "DARNER_MENU_ARGS", "DARNER_RELAUNCHED_FROM", "DARNER_PRELOAD", "DARNER_CLEAR_SHADERS" })
                psi.EnvironmentVariables.Remove(k);
            return psi;
        }

        ToolStripDropDown playMenu;
        double playMenuClosedAt = -1000;

        /// <summary>The ⋯ menu beside Play: the same dark list as the console dropdown, of actions instead of choices.</summary>
        void ShowPlayMenu(Control at = null)
        {
            at = at ?? menuButton;
            if (playMenu != null && playMenu.Visible) { playMenu.Close(); return; }
            if (Anim.Now - playMenuClosedAt < 250) return; // this click is the one that just closed the menu
            playMenu?.Dispose();
            var items = new List<(string Text, Action Do)>
            {
                (L.T("Open game folder"), () => { if (Package.IsGameDir(gameDirBox.Text.Trim())) OpenFolder(gameDirBox.Text.Trim()); else ShowPage(tabSettings); }),
                (L.T("Open log"), () => OpenPath(pkg.LogFile)),
                (L.T("Saves folder"), () => OpenFolder(pkg.DataDir)),
                (L.T("Package folder"), () => OpenFolder(pkg.Root)),
                (L.T("Copy bug report"), CopyBugReport),
                (L.T(File.Exists(Tools.GameShortcutPath) ? "Remake desktop shortcut" : "Create desktop shortcut"), MakeGameShortcut),
            };
            float k = DeviceDpi / 96f * Theme.Zoom;
            var font = Theme.Z(Theme.Pick("Text Medium", 9.75f));
            var list = new ChoiceList(items.Select(x => x.Text).ToArray(), -1, (int)(16 * k)) { Font = font, RowDip = 36 };
            int w = items.Max(x => TextRenderer.MeasureText(x.Text, font).Width) + (int)(48 * k);
            list.Size = new Size(Math.Max(w, (int)(200 * k)), list.HeightFor(k));
            var host = new ToolStripControlHost(list) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = list.Size };
            playMenu = new ToolStripDropDown { Padding = Padding.Empty, Margin = Padding.Empty, DropShadowEnabled = false, AutoSize = false, Size = list.Size };
            playMenu.Items.Add(host);
            using (var path = Theme.Rounded(new RectangleF(0, 0, list.Width, list.Height), 4 * k))
                playMenu.Region = new Region(path);
            playMenu.Closed += (s, e) => playMenuClosedAt = Anim.Now;
            list.Picked += i => { playMenu.Close(); BeginInvoke(items[i].Do); };
            // under the button, right edges lined up so the menu stays over the window
            playMenu.Show(at, new Point(at.Width - list.Width, at.Height + (int)(6 * k)));
        }

        void StopGame()
        {
            if (game == null) return;
            if (restartWait != null) { SetStatus(L.T("Darner is starting the game again. Stop it once it's running."), Theme.PictureWarn); return; }
            if (stopTimer != null)
            {
                // already asked to close and still going: offer to end it at once
                if (Dialog.Show(Headless ? null : this, L.T("Force the game to stop?"), L.T("The game is still saving its compiled pipelines. If you stop it now, you lose them and the next start compiles them again."),
                        new[] { L.T("Wait"), L.T("Force stop") }) == 1)
                    KillGame();
                return;
            }
            if (Dialog.Show(Headless ? null : this, L.T("Stop the game?"), darner
                    ? L.T("You lose any progress since your last save. Ignition closes the game like its window's close button does, so Darner keeps the pipelines it compiled and the next start is quicker.")
                    : L.T("You lose any progress since your last save. Ignition closes the game like its window's close button does, so larp keeps the pipelines it compiled and the next start is quicker."),
                    new[] { L.T("Cancel"), L.T("Stop game") }) != 1)
                return;
            CloseGameGently();
        }

        const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        Timer stopTimer;
        bool closeWhenGameEnds;

        /// <summary>Asks the game to close as its window's close button does: larp then writes the pipelines it compiled to
        /// cache\ before it ends (killing it lost them, so every start compiled them again). Killed if it hasn't ended in 60 s.</summary>
        void CloseGameGently()
        {
            if (game == null || restartWait != null) return;
            IntPtr window = IntPtr.Zero;
            try { game.Refresh(); window = game.MainWindowHandle; } catch { }
            if (window == IntPtr.Zero || !PostMessage(window, WM_SYSCOMMAND, (IntPtr)SC_CLOSE, IntPtr.Zero)) { KillGame(); return; }
            stoppedByUser = true;
            Log("stop: asked the game to close; it saves its compiled pipelines first");
            SetStatus(darner ? L.T("Closing the game. Darner is saving its compiled pipelines…") : L.T("Closing the game. larp is saving its compiled pipelines…"), Color.FromArgb(220, 220, 220));
            stopTimer?.Dispose();
            stopTimer = new Timer { Interval = 60000 };
            stopTimer.Tick += (s, e) => { Log("stop: the game didn't close in 60 s; ending it"); KillGame(); };
            stopTimer.Start();
        }

        bool stoppedByUser;

        void KillGame()
        {
            stopTimer?.Dispose(); stopTimer = null;
            stoppedByUser = true;
            try { game?.Kill(); } catch (Exception ex) { Log("stop: " + ex.Message); }
        }

        void OnGameExited(int code)
        {
            FlushLog();
            Log("exit " + code);
            QuitHotkey.Stop();
            HiddenCursor.Stop();
            // F1's SAVE AND RESTART: that darner.exe ended (with 0) after starting the next one through PowerShell
            if (darner && code == 0 && !stoppedByUser && game != null && FollowDarnerRestart(game)) return;
            if (!darner && !stoppedByUser && !preloading && ForkLaunch.Restarts(pkg, code))
            {
                // a fork's F10 > Restart now ends larp with 199: its script starts the game again, and so does Ignition
                // (no crash page, and the launcher doesn't close for it)
                game?.Dispose();
                game = null;
                stopTimer?.Dispose(); stopTimer = null;
                lastExit = code;
                AddPlayTime();
                SetRunning(false);
                UpdatePlaytime();
                Log("restarting the game (exit 199: the game asked for it)");
                SetStatus(L.T("The game asked to be started again. Starting it…"), Theme.Good);
                var wait = new Timer { Interval = 2000 };
                wait.Tick += (s, e) => { wait.Dispose(); if (!IsDisposed && game == null) Launch(); };
                wait.Start();
                return;
            }
            FinishGameExit(code);
        }

        Timer restartWait;

        /// <summary>Whether the darner.exe that just ended left a PowerShell starting it again (F1's SAVE AND RESTART,
        /// which also opens a console window of its own). If so, the game counts as running on: the new darner.exe
        /// is followed as the game once it is there, or the run ends after all when it doesn't come.</summary>
        bool FollowDarnerRestart(Process ended)
        {
            List<int> shells;
            try { shells = Darner.Children(ended.Id, "powershell.exe"); }
            catch (Exception ex) { Log("restart check: " + ex.Message); return false; }
            if (shells.Count == 0) return false;
            Log("Darner is starting the game again (F1 > SAVE AND RESTART)…");
            SetStatus(L.T("Darner is starting the game again…"), Color.FromArgb(220, 220, 220));
            var began = DateTime.Now;
            restartWait = new Timer { Interval = 500 };
            restartWait.Tick += (s, e) =>
            {
                Process next = null;
                foreach (int shell in shells)
                {
                    foreach (int pid in Darner.Children(shell, Darner.ExeName))
                    {
                        try { next = Process.GetProcessById(pid); break; }
                        catch { } // ended already
                    }
                    if (next != null) break;
                }
                bool waiting = shells.Any(pid => { try { using (var p = Process.GetProcessById(pid)) return !p.HasExited; } catch { return false; } });
                if (next == null && waiting && (DateTime.Now - began).TotalSeconds < 90) return; // PowerShell waits 3 s first
                restartWait.Dispose(); restartWait = null;
                if (next == null)
                {
                    Log("Darner didn't start the game again.");
                    FinishGameExit(0);
                    return;
                }
                AdoptDarner(ended, next);
            };
            restartWait.Start();
            return true;
        }

        /// <summary>Follows the darner.exe F1's restart started as the game: Stop, the quit hotkey, the play time and the
        /// crash code go on with it. Its output goes to its own console window and Darner's log, not play.log.</summary>
        void AdoptDarner(Process ended, Process next)
        {
            try { ended.Dispose(); } catch { }
            game = next;
            try { logWriter = new StreamWriter(pkg.LogFile, true, new UTF8Encoding(false)) { AutoFlush = true }; } catch { }
            Log("Darner started the game again (process " + next.Id + "). Its output now goes to its own window and to Darner's log in " + Darner.Shown(Darner.LogsDir()) + ".");
            next.Exited += (s, e) =>
            {
                int c = 0;
                try { next.WaitForExit(); c = next.ExitCode; } catch { }
                lock (logLock) { logWriter?.Dispose(); logWriter = null; }
                try { BeginInvoke((Action)(() => OnGameExited(c))); } catch { }
            };
            try { next.EnableRaisingEvents = true; }
            catch (Exception ex) { Log("can't follow the new darner.exe: " + ex.Message); game = null; next.Dispose(); FinishGameExit(0); return; }
            WatchQuitKeys();
            WatchGameWindow(next);
            SetStatus(L.T("Running."), Theme.Good);
        }

        /// <summary>The game's window named Grand Theft Auto VI, with the game's logo, in place of "Americas".</summary>
        void WatchGameWindow(Process p)
        {
            GameWindow.Watch(p, Package.Asset(pkg.Root, "logos", "symbol_logo.png"), Application.ExecutablePath, taskbarIdentity: darner,
                line => { try { BeginInvoke((Action)(() => Log(line))); } catch { } });
            GameWindow.ShowTitleStats = Package.ReadIni(pkg.LauncherIni).TryGetValue("title_stats", out string ts) && ts == "1";
            GameWindow.KeepTitleClean(p);
            ApplyGameAudio(p);
        }

        void FinishGameExit(int code)
        {
            game?.Dispose();
            game = null;
            stopTimer?.Dispose(); stopTimer = null;
            lastExit = code;
            try { ModsHold.Release(pkg); } catch (Exception ex) { Log("mods held back for the start without mods: " + ex.Message); }
            if (darner)
            {
                // what was changed in F1 meanwhile shows in Ignition too
                try { SyncDarnerChoices(write: false); }
                catch (Exception ex) { Log("Darner's settings file: " + ex.Message); }
            }
            if (preloading)
            {
                // a shader run: no play time, no crash page for a stop
                preloading = false; presenceDoing = null;
                SetRunning(false);
                UpdatePresence();
                UpdateCacheNote();
                var sum = lastShaderSummary;
                if (code != 0 && !stoppedByUser) SetStatus(L.F("Preparing shaders ended with code {0}. The Log tab has the details.", code), Theme.Bad);
                else if (sum == null) SetStatus(stoppedByUser ? L.T("Stopped before the shaders were done.") : L.T("Shaders prepared."), stoppedByUser ? Theme.Bad : Theme.Good);
                else if (sum.Value.Compiled > 0) SetStatus(L.F("Compiled {0} new shaders. {1} were already compiled.", sum.Value.Compiled.ToString("N0"), sum.Value.Loaded.ToString("N0")), Theme.Good);
                else SetStatus(L.F("Nothing new to compile. All {0} shaders were already compiled.", sum.Value.Made.ToString("N0")), Theme.Good);
                return;
            }
            if (GitHubChecksOn) { modsPage.CheckVise(); modsPage.Scan(false); } // a VISE update found while the game ran goes in now; mods updated meanwhile
            UpdatePresence();
            if (closeWhenGameEnds) { AddPlayTime(); BeginInvoke((Action)Close); return; }
            if (Headless)
            {
                // started by the shortcut and never shown: end with the game, or show the window for a crash
                if (code == 0 || stoppedByUser) { AddPlayTime(); BeginInvoke((Action)Close); return; }
                Reveal();
            }
            SetRunning(false);
            zipDelay?.Start();
            string session = AddPlayTime();
            if (session != null) { lastSession = session; lastSessionEnd = DateTime.Now; }
            UpdatePlaytime();
            UpdatePresence();
            UpdateCacheNote();
            FillModList();
            if (code == 0 || stoppedByUser)
                SetStatus(session != null ? L.F("The game ended after {0}.", session) : L.T("The game ended."), Color.FromArgb(220, 220, 220));
            else
            {
                ShowCrashCode(code);
                SetStatus(L.F("The game closed with code {0}. The Crash tab explains what it usually means, and the Log tab has the details.", code), Theme.Bad);
            }
        }

        void SetRunning(bool running)
        {
            HeroPanel.GameRunning = running;
            playButton.Running = running;
            consoleBox.Enabled = !running;
            foreach (Control c in new Control[] { gameDirBox, fpsSlider, budgetDefault, introBox, clearCacheButton, noModsBox, repoBox, prepareButton, smoothBox })
                if (c != null) c.Enabled = !running;
            if (modList != null) foreach (Control c in modList.Controls) c.Enabled = !running;
            gameGraphicsRunning?.Invoke(running);
            UpdateBudgetEnabled();
            UpdateShellState();
            if (running) SetStatus(darner ? L.T("Running. The first start of each Darner version prepares every shader in a separate window before the game opens. That takes a while.")
                                          : L.T("Running. The first few runs translate shaders, so loading is slow at first."), Theme.Good);
        }

        void SetStatus(string text, Color color)
        {
            heroStatus.Text = text;
            // The status sits on the picture: a light design's darker Good/Bad would not read there.
            if (color == Theme.Good) color = Theme.PictureGood;
            else if (color == Theme.Bad) color = Theme.PictureBad;
            heroStatus.ForeColor = color;
            LayoutHero();
        }

        static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

        // ---------------------------------------------------------------- log view

        /// <summary>A line from the game: into play.log at once, into the window at the next tick.</summary>
        void GameLine(string line)
        {
            if (line.IndexOf("every queued one is made", StringComparison.Ordinal) >= 0) NoteShaderSummary(line);
            lock (logLock) { try { logWriter?.WriteLine(line); } catch { } }
            pending.Enqueue(line);
        }

        /// <summary>A line of the launcher's own: in the window, and in play.log while it is open.</summary>
        void Log(string line)
        {
            lock (logLock) { try { logWriter?.WriteLine(line); } catch { } }
            pending.Enqueue(line);
            FlushLog();
        }

        const int MaxLogChars = 200_000;

        void FlushLog()
        {
            if (pending.IsEmpty || logBox == null) return;
            var sb = new StringBuilder();
            int n = 0;
            while (n++ < 5000 && pending.TryDequeue(out string l)) sb.Append(l).Append("\r\n");
            if (logBox.TextLength + sb.Length > MaxLogChars)
            {
                string all = logBox.Text + sb;
                int cut = all.IndexOf('\n', all.Length - MaxLogChars / 2);
                logBox.Text = cut >= 0 ? all.Substring(cut + 1) : all;
            }
            else logBox.AppendText(sb.ToString());
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        // ---------------------------------------------------------------- helpers

        void OpenPath(string path)
        {
            if (!File.Exists(path)) { SetStatus(L.F("Not there yet: {0}", Path.GetFileName(path)), Color.FromArgb(220, 220, 220)); return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch { try { Process.Start("notepad.exe", Quote(path)); } catch (Exception ex) { SetStatus(ex.Message, Theme.Bad); } }
        }

        void OpenFolder(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", Quote(dir)) { UseShellExecute = true });
            }
            catch (Exception ex) { SetStatus(ex.Message, Theme.Bad); }
        }

        // ---------------------------------------------------------------- updating from a dropped-in larp.zip

        Label buildNote;

        /// <summary>The BUILD line as About shows it: a fork in a few words ("GimzzyLarpV4.0.4 (a larp fork)"), larp's own as it is.</summary>
        static string BuildText(string line) => PackageUpdate.ForkName(line) != null ? PackageUpdate.Describe(line) : line;
        PillRadio[] openingPills;
        FileSystemWatcher zipWatch;
        Timer zipDelay;
        bool updating;
        readonly HashSet<string> zipsAnswered = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // "path|time" said no to

        void StartUpdateWatch()
        {
            PackageUpdate.Cleanup(pkg.Root); // what an earlier update left (the old Ignition.exe, once it has quit)
            zipDelay = new Timer { Interval = 1500 };
            zipDelay.Tick += (s, e) => { zipDelay.Stop(); CheckForUpdate(); };
            try
            {
                zipWatch = new FileSystemWatcher(pkg.Root, "*.zip") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler poke = (s, e) => { try { BeginInvoke((Action)(() => { zipDelay.Stop(); zipDelay.Start(); })); } catch { } };
                zipWatch.Created += poke; zipWatch.Changed += poke;
                zipWatch.Renamed += (s, e) => poke(s, e);
                zipWatch.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log("can't watch the folder for updates: " + ex.Message); }
            zipDelay.Start(); // a zip that is there already
        }

        static string ZipKey(string path) { try { return path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { return path; } }

        void CheckForUpdate()
        {
            if (updating || IsDisposed || darner) return; // a larp zip is for larp: with Darner, Settings switches back first
            if (intro != null) { zipDelay.Start(); return; } // after the opening
            if (game != null && !game.HasExited) return; // asked again when the game ends
            if (OwnedForms.Length > 0 || !ContainsFocus && Form.ActiveForm != null && Form.ActiveForm != this && Form.ActiveForm.Modal) { zipDelay.Start(); return; }
            PackageUpdate u = null;
            try
            {
                foreach (string z in Directory.GetFiles(pkg.Root, "*.zip").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    if (zipsAnswered.Contains(ZipKey(z))) continue;
                    try { u = PackageUpdate.Read(z); }
                    catch (IOException) { zipDelay.Start(); return; } // still being copied in: try again shortly
                    catch (InvalidDataException) { zipsAnswered.Add(ZipKey(z)); continue; } // not a zip after all
                    if (u != null) break;
                    zipsAnswered.Add(ZipKey(z)); // a zip, but not a larp package
                }
            }
            catch (Exception ex) { Log("update check: " + ex.Message); return; }
            if (u == null) return;

            string zipName = Path.GetFileName(u.ZipPath);
            string now = pkg.BuildInfo();
            DateTime? tNow = PackageUpdate.BuiltAt(now), tNew = PackageUpdate.BuiltAt(u.BuildLine);
            Version vNow = PackageUpdate.LarpVersion(now), vNew = PackageUpdate.LarpVersion(u.BuildLine);
            if (vNow != null && vNew != null)
            {
                // versions say it better than dates; same version, same build
                tNow = new DateTime(2000, 1, 1); tNew = tNow.Value.AddDays(vNew.CompareTo(vNow));
            }
            else if (u.IsFork && PackageUpdate.ForkBase(now) != null && PackageUpdate.ForkBase(now) == PackageUpdate.ForkBase(u.BuildLine))
            {
                // the fork that is installed: its versions, where both names give one, else the same build
                Version fNow = PackageUpdate.ForkVersion(now), fNew = PackageUpdate.ForkVersion(u.BuildLine);
                tNow = new DateTime(2000, 1, 1);
                tNew = fNow != null && fNew != null ? tNow.Value.AddDays(PackageUpdate.Compare(fNew, fNow))
                     : PackageUpdate.ForkName(now) == PackageUpdate.ForkName(u.BuildLine) ? tNow : (DateTime?)null;
                if (tNew == null) tNow = null;
            }
            string fmt(string line) => PackageUpdate.Describe(line) ?? (line.Length > 0 ? line : L.T("unknown"));
            string versions = L.F("Yours: {0}\nIn the zip: {1}", fmt(now), fmt(u.BuildLine));
            string keeps = L.T("Ignition keeps your saves, settings, options and game folder, then moves the zip to the Recycle Bin.");
            if (u.IsPatch && !File.Exists(pkg.LarpExe)) { zipsAnswered.Add(ZipKey(u.ZipPath)); return; } // an update-only zip, with nothing to update
            string title, verb;
            if (tNow.HasValue && tNew.HasValue && tNew.Value == tNow.Value) { title = L.T("Same build"); verb = L.T("Install anyway"); versions = L.F("{0} holds the build you already have.", zipName) + "\n\n" + versions; }
            else if (tNow.HasValue && tNew.HasValue && tNew.Value < tNow.Value) { title = L.T("Older build"); verb = L.T("Install older build"); versions = L.F("{0} holds an older build than yours.", zipName) + "\n\n" + versions; }
            else if (u.IsFork) { title = L.T("larp fork found"); verb = L.T("Install the fork"); versions = L.F("{0} holds a fork of larp, which is a build someone else made from larp with their own changes.", zipName) + "\n\n" + versions; }
            else { title = L.T("Update found"); verb = L.T("Update"); versions = L.F("{0} holds a new build of larp.", zipName) + "\n\n" + versions; }
            if (u.IsFork)
                keeps = u.Findings() + "\n\n" + keeps + "\n\n" + L.T("Ignition starts the fork with its own options (options.ini and bin\\extra-env.txt). Your saves and settings stay in Ignition's data folder. If the fork kept saves somewhere else, bring them over with Saves > Transfer saves. Ignition doesn't offer larp updates while a fork is installed, but Check now in Settings still finds them.");

            int answer = Dialog.Show(this, title, versions + "\n\n" + keeps, new[] { L.T("Not now"), verb });
            if (answer != 1) { zipsAnswered.Add(ZipKey(u.ZipPath)); return; }
            ApplyUpdate(u);
        }

        string installingFrom; // the GitHub repository of the larp being installed, kept once it is in

        /// <summary>What of Mods lives in bin\ (VISE, the installed mods, ReShade), named for the question before a
        /// larp update; null when there is nothing.</summary>
        string ModsInBin()
        {
            var parts = new List<string>();
            var pkg = this.pkg.Larp; // larp's own, with Darner chosen too
            try
            {
                if (Vise.Installed(pkg)) parts.Add(Vise.InstalledVersion(pkg) is string v ? "VISE " + v : "VISE");
                var mods = new ModInstaller(pkg, () => null).List();
                if (mods.Count > 0) parts.Add(string.Join(", ", mods.Select(m => m.Name)));
                if (ReShade.Installed(pkg)) parts.Add(ReShade.InstalledVersion(pkg) is Version r ? "ReShade " + r : "ReShade");
            }
            catch (Exception ex) { Log("mods before the update: " + ex.Message); }
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        void ApplyUpdate(PackageUpdate u, Action done = null)
        {
            // a full update replaces bin\, where VISE, the mods' files and ReShade are: asked whether they come along
            bool dropMods = false;
            if (!u.IsPatch && ModsInBin() is string what)
            {
                int pick = Dialog.Show(this, L.T("Keep your mods?"),
                    L.F("Installing this larp replaces bin\\, where these are kept: {0}.", what) + "\n\n"
                    + L.T("Update with mods. They move into the new build as they are.") + "\n"
                    + L.T("Update without mods. Ignition uninstalls every mod, and VISE and ReShade stay with the old bin\\. You can install them again from Mods whenever you like.") + "\n\n"
                    + L.T("Mods made for one larp build usually work on the next. If the game crashes after the update, update without them."),
                    new[] { L.T("Cancel"), L.T("Update without mods"), L.T("Update with mods") });
                if (pick != 1 && pick != 2)
                {
                    zipsAnswered.Add(ZipKey(u.ZipPath));
                    installingFrom = null;
                    try { done?.Invoke(); } catch { }
                    LayerInstallEnded(false);
                    SetStatus(L.T("Not updated; nothing was changed."), Theme.DialogText);
                    return;
                }
                dropMods = pick == 1;
                u.KeepMods = !dropMods;
                Log("larp update " + (dropMods ? "without" : "with") + " mods (" + what + ")");
            }
            updating = true;
            UpdatePresence();
            playButton.Enabled = false;
            consoleBox.Enabled = false;
            Action<string> say = text => { try { BeginInvoke((Action)(() => SetStatus(text, Color.FromArgb(220, 220, 220)))); } catch { } };
            System.Threading.Tasks.Task.Run(() =>
            {
                // the saves are never touched by an update, but a copy costs little and covers the unexpected
                say(L.T("Backing up your saves…"));
                try { Tools.BackupSaves(pkg); }
                catch (Exception ex) { throw new IOException(L.T("Ignition couldn't back up your saves, so it didn't start the update.") + " " + ex.Message, ex); }
                var result = u.Apply(pkg, say);
                if (dropMods)
                {
                    // the new bin\ has no VISE, mod files or ReShade: what the mods wrote elsewhere goes too
                    try { new ModInstaller(pkg.Larp, () => null).DropAll(); }
                    catch (Exception ex) { Log("mods after the update: " + ex.Message); }
                    try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { [pkg.Larp.ModKey("vise_version")] = "" }); } catch { }
                }
                return result;
            }).ContinueWith(t => BeginInvoke((Action)(() =>
            {
                updating = false;
                UpdatePresence();
                playButton.Enabled = true;
                consoleBox.Enabled = true;
                try { done?.Invoke(); } catch { }
                if (t.IsFaulted) installingFrom = null;
                UpdateBackupNote();
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    Log("update failed: " + ex);
                    SetStatus(L.T("The update failed; nothing was changed."), Theme.Bad);
                    zipsAnswered.Add(ZipKey(u.ZipPath));
                    Dialog.Show(this, L.T("Update failed"), L.T("Nothing was changed.") + "\n\n" + ex.Message
                        + (ex is IOException || ex is UnauthorizedAccessException ? "\n\n" + L.T("A file in bin\\ may be open in another program.") : ""));
                    LayerInstallEnded(false);
                    return;
                }
                var r = t.Result;
                if (installingFrom != null)
                {
                    try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { ["larp_repo_installed"] = installingFrom }); }
                    catch (Exception ex2) { Log("launcher.ini: " + ex2.Message); }
                    installingFrom = null;
                }
                string info = pkg.BuildInfo();
                if (buildNote != null && !darner) buildNote.Text = BuildText(info);
                try { LoadSettings(); } catch { }
                SetStatus(L.F("Updated larp to {0}.", PackageUpdate.Describe(info) ?? L.T("the zip's build")), Theme.Good);
                // larp got for a switch to it: saved before anything starts Ignition again, asked about after
                bool switched = LayerInstallEnded(true, ask: false);
                if (r.LauncherReplaced)
                {
                    if (Dialog.Show(this, L.T("Updated"), L.T("Ignition also updated the launcher. Restart now to use the new version?"), new[] { L.T("Later"), L.T("Restart") }) == 1)
                    {
                        try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { WorkingDirectory = pkg.Root }); Close(); }
                        catch (Exception ex) { SetStatus(ex.Message, Theme.Bad); }
                    }
                }
                if (switched && !IsDisposed) Restart(); // the switch the player asked for: Ignition opens again with it
            })));
        }

        // ---------------------------------------------------------------- tools: controls, saves, cache, report, play time, shortcut

        Label backupNote, cacheNote, buildChoiceNote;
        PillButton clearCacheButton;
        DateTime? gameStarted;
        int? lastExit;
        bool countingCache;

        /// <summary>Set by Program when larp was installed just before this window opened.</summary>
        public bool FreshInstall { get; set; }
        /// <summary>The install this new one took the player's settings and saves from, or null.</summary>
        public string CarriedFrom { get; set; }

        /// <summary>Started from the Grand Theft Auto VI shortcut: the window stays hidden, the game starts at once and
        /// Ignition runs unseen beside it (play time, Discord, the log), then ends with it. The window shows only when
        /// the game can't start or ends in a crash.</summary>
        public bool Headless { get; set; }

        protected override void SetVisibleCore(bool value)
        {
            if (Headless && value)
            {
                if (!IsHandleCreated) { CreateHandle(); BeginInvoke((Action)StartHeadless); }
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        void StartHeadless()
        {
            // what Launch would ask about on screen: show the window for it instead
            if (!Package.IsGameDir(gameDirBox.Text.Trim()) || !File.Exists(pkg.LayerExe)) { Reveal(); Launch(); return; }
            UpdatePresence(); // connect to Discord first, as an ordinary start does while its window opens
            Launch();
            if (game == null) { Reveal(); return; }
            ShowTray();
            // Discord may not have taken the first activity of a process it has only just met: say it again
            foreach (int ms in new[] { 4000, 15000 })
            {
                var again = new Timer { Interval = ms };
                again.Tick += (s, e) => { again.Dispose(); presence?.Resend(); UpdatePresence(); };
                again.Start();
            }
        }

        NotifyIcon tray;

        /// <summary>While the game runs from the shortcut: Ignition in the tray, to stop the game safely or open the window.</summary>
        void ShowTray()
        {
            if (tray != null) return;
            Icon icon = null;
            try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Font = Theme.Z(Theme.Small) };
            void Item(string text, Action a)
            {
                var it = new ToolStripMenuItem(text) { Padding = new Padding(0, Z(5), Z(30), Z(5)) };
                it.Click += (s, e) => a();
                menu.Items.Add(it);
            }
            Item(L.T("Stop GTA VI"), () => { if (game != null) StopGame(); });
            Item(L.T("Open Ignition"), Reveal);
            tray = new NotifyIcon { Icon = icon ?? SystemIcons.Application, Text = L.T("Ignition: GTA VI is running"), ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => Reveal();
        }

        void HideTray()
        {
            if (tray == null) return;
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            tray = null;
        }

        /// <summary>Shows the window after all, as an ordinary start.</summary>
        void Reveal()
        {
            if (!Headless) return;
            Headless = false;
            HideTray();
            Show();
        }

        /// <summary>Settings > Launcher > larp build: "auto", "nvidia" or "amd".</summary>
        string LarpBuildChoice
        {
            get
            {
                string v = Package.ReadIni(pkg.LauncherIni).TryGetValue("larp_build", out string s) ? s.ToLowerInvariant() : "auto";
                return v == "nvidia" || v == "amd" ? v : "auto";
            }
        }

        void UpdateBuildNote()
        {
            if (buildChoiceNote == null) return;
            string choice = LarpBuildChoice, card = GitHub.GpuFlavour() == "amd" ? "AMD" : "NVIDIA";
            string installed = PackageUpdate.LarpFlavour(pkg.BuildInfo());
            string chosen = choice == "amd" ? L.T("AMD (test)") : "NVIDIA";
            string text = choice == "auto" ? L.F("Auto picks the build for your graphics card, which is {0}.", card)
                : choice != card.ToLowerInvariant() ? L.F("Updates use the {0} build instead of the one Auto would pick ({1}).", chosen, card)
                : L.F("Updates use the {0} build.", chosen);
            if (installed != null && installed != GitHub.Flavour(choice))
                text += " " + L.F("You have the {0} build installed. Check now offers the other one.", installed == "amd" ? "AMD" : "NVIDIA");
            buildChoiceNote.Text = text;
        }

        /// <summary>Opens controls.ini, made from larp's controls.example.ini the first time.</summary>
        void EditControls()
        {
            string ini = Path.Combine(pkg.Root, "controls.ini"), example = Path.Combine(pkg.Root, "controls.example.ini");
            if (!File.Exists(ini))
            {
                if (!File.Exists(example))
                {
                    Dialog.Show(this, L.T("Controls"), L.T("This larp build has no controls.example.ini, so it may not read controls.ini yet. Update larp to get it."));
                    return;
                }
                try { File.Copy(example, ini); }
                catch (Exception ex) { Dialog.Show(this, L.T("Controls"), "Couldn't make controls.ini.\n\n" + ex.Message); return; }
            }
            try { Process.Start(new ProcessStartInfo("notepad.exe", Quote(ini)) { UseShellExecute = true }); }
            catch { OpenPath(ini); }
        }

        void BackupSavesNow()
        {
            SetStatus(L.T("Backing up your saves…"), Color.FromArgb(220, 220, 220));
            System.Threading.Tasks.Task.Run(() => Tools.BackupSaves(pkg)).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        UpdateBackupNote();
                        if (t.IsFaulted) { SetStatus(L.T("The backup failed:") + " " + t.Exception.GetBaseException().Message, Theme.Bad); return; }
                        if (t.Result == null) { SetStatus(L.T("No saves to back up yet."), Color.FromArgb(220, 220, 220)); return; }
                        SetStatus(L.F("Saves backed up to {0}.", "backups\\" + Path.GetFileName(t.Result)), Theme.Good);
                    }));
                }
                catch { }
            });
        }

        void UpdateBackupNote()
        {
            if (backupNote == null) return;
            var all = Tools.Backups(pkg);
            backupNote.Text = (darner ? L.T("Before each Darner update, Ignition zips a copy of Darner's data folder (the game's saves and settings) into backups\\. It keeps the newest 10.")
                                      : L.T("Before each larp update, Ignition zips a copy of data\\ (the game's saves and settings) into backups\\. It keeps the newest 10.")) + " "
                            + (all.Count == 0 ? L.T("No backups yet.") : L.F("Newest: {0}", all[0].LastWriteTime.ToString("d MMM yyyy, HH:mm") + " (" + Tools.Size(all[0].Length) + ")."));
        }

        void UpdateCacheNote()
        {
            if (cacheNote == null || countingCache || !IsHandleCreated) return; // counted again once the window is shown
            countingCache = true;
            System.Threading.Tasks.Task.Run(() => Tools.CacheSize(pkg)).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        countingCache = false;
                        cacheNote.Text = (darner
                                          ? L.F("Darner's translated shaders and compiled pipelines, in {0}: {1}. Clearing them can fix broken graphics. The next start makes them again before the game opens, which takes a while.", Darner.Shown(pkg.CacheDir), Tools.Size(t.Result))
                                          : L.F("The translated shaders and compiled pipelines in cache\\: {0}. Clearing it can help after a larp update or with broken graphics. The first loads are slow again while larp rebuilds it.", Tools.Size(t.Result)))
                                       + " " + L.T("Close the game with its own close button or Stop instead of Task Manager, so it keeps what it compiled for the next start.");
                    }));
                }
                catch { countingCache = false; }
            });
        }

        void ClearShaderCache()
        {
            if (game != null) return;
            if (darner)
            {
                // Darner's own command: it knows which of its cache's folders are shaders
                if (Dialog.Show(this, L.T("Clear the shader cache?"), L.T("Ignition deleted Darner's translated shaders and compiled pipelines. Its next start makes them again before the game opens, which takes a while. Ignition didn't touch your saves or Darner's settings."),
                        new[] { L.T("Cancel"), L.T("Clear cache") }) != 1) return;
                RunDarnerTool("clear-shaders", L.T("Clearing the shader cache…"), L.T("The shader cache is cleared."), UpdateCacheNote);
                return;
            }
            if (Dialog.Show(this, L.T("Clear the shader cache?"), "All of GTA VI's shaders are deleted, for every console (Series X and S), in cache\\ and wherever else larp kept them. larp translates the shaders again as you play, so the first loads are slow again. "
                    + "Your saves aren't touched.", new[] { L.T("Cancel"), L.T("Clear cache") }) != 1) return;
            clearCacheButton.Enabled = false;
            System.Threading.Tasks.Task.Run(() => Tools.ClearCache(pkg)).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        clearCacheButton.Enabled = game == null;
                        UpdateCacheNote();
                        if (t.IsFaulted) SetStatus(L.T("Couldn't clear the cache:") + " " + t.Exception.GetBaseException().Message, Theme.Bad);
                        else if (t.Result > 0) SetStatus(L.F("{0} cache files are in use, so Ignition left them. Close whatever is using them and clear again.", t.Result), Theme.Bad);
                        else SetStatus(L.T("The shader cache is cleared."), Theme.Good);
                        ForgetShaderSummary();
                    }));
                }
                catch { }
            });
        }

        void CopyBugReport()
        {
            string budget = budgetDefault.Checked ? "default" : StreamBudget + " MB";
            string report = Tools.BugReport(pkg, "Series " + (seriesS ? "S" : "X"), FrameRate, budget, introBox.Checked,
                                             Package.IsGameDir(gameDirBox.Text.Trim()), lastExit);
            try
            {
                Clipboard.SetText(report);
                SetStatus(darner ? L.T("Bug report copied. Paste it into Darner's Discord server or an issue, and attach the zip that ZIP LOGS (Settings > Game) makes.")
                                 : L.T("Bug report copied. Paste it into larp's Fluxer channel or a GitHub issue, and attach logs\\play.log for the whole log."), Theme.Good);
            }
            catch (Exception ex) { SetStatus(L.T("Couldn't copy:") + " " + ex.Message, Theme.Bad); }
        }

        void MakeShortcut()
        {
            try { Tools.CreateShortcut(); SetStatus(L.T("Made Ignition on the desktop."), Theme.Good); }
            catch (Exception ex) { SetStatus(L.T("Couldn't make the shortcut:") + " " + ex.Message, Theme.Bad); }
        }

        void MakeGameShortcut()
        {
            try { Tools.CreateGameShortcut(Package.Asset(pkg.Root, "logos", "symbol_logo.png")); SetStatus(L.T("Ignition put a Grand Theft Auto VI shortcut on the desktop. It starts the game through Ignition."), Theme.Good); }
            catch (Exception ex) { SetStatus(L.T("Couldn't make the shortcut:") + " " + ex.Message, Theme.Bad); }
        }

        Timer shortcutRetry;

        /// <summary>After the first install: asks once whether to put a shortcut on the desktop.</summary>
        void OfferShortcut()
        {
            if (IsDisposed || File.Exists(Tools.ShortcutPath)) return;
            if (intro != null || OwnedForms.Length > 0 || updating)
            {
                if (shortcutRetry == null) { shortcutRetry = new Timer { Interval = 1500 }; shortcutRetry.Tick += (s, e) => { shortcutRetry.Stop(); OfferShortcut(); }; }
                shortcutRetry.Start();
                return;
            }
            if (Dialog.Show(this, L.T("Desktop shortcut"), darner ? L.T("Darner is installed. Put a shortcut to Ignition on the desktop?") : L.T("larp is installed. Put a shortcut to Ignition on the desktop?"), new[] { L.T("No"), L.T("Add shortcut") }) == 1)
                MakeShortcut();
        }

        /// <summary>Adds the session that just ended to the total in launcher.ini; returns its length, or null.</summary>
        string AddPlayTime()
        {
            if (!gameStarted.HasValue) return null;
            var session = PlayedSession(); // without the time spent building shaders
            StopShaderWatch();
            gameStarted = null;
            if (session.TotalSeconds < 5) return null;
            try
            {
                var ini = Package.ReadIni(pkg.LauncherIni);
                long total = ini.TryGetValue("play_seconds", out string s) && long.TryParse(s, out long v) ? v : 0;
                Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string>
                {
                    ["play_seconds"] = (total + (long)session.TotalSeconds).ToString(),
                    ["last_session"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ", " + (long)session.TotalSeconds + " s",
                });
            }
            catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
            return Tools.Duration(session);
        }

        /// <summary>The Play page's line when nothing is going on: with the play time so far.</summary>
        string ReadyText()
        {
            var ini = Package.ReadIni(pkg.LauncherIni);
            long total = ini.TryGetValue("play_seconds", out string s) && long.TryParse(s, out long v) ? v : 0;
            return L.T("Ready."); // the play time has its own place on the Play page
        }

        // ---------------------------------------------------------------- updates from GitHub

        BoxCheck githubBox;
        Label githubNote;
        bool githubChecking;
        Timer githubRetry;
        GitHub.LarpOffer larpOffer;
        GitHub.Release ignitionOffer;
        GitHub.Asset ignitionAsset;
        Version ignitionVersion;

        bool GitHubChecksOn => !(Package.ReadIni(pkg.LauncherIni).TryGetValue("github_updates", out string v) && v == "0");

        /// <summary>Looks for new releases of Ignition and larp on GitHub, off the UI thread, then offers them. At start
        /// it stays quiet about errors and versions you skipped; <paramref name="manual"/> (Check now) reports both.</summary>
        void StartGitHubCheck(bool manual)
        {
            if (githubChecking) return;
            githubChecking = true;
            if (manual && githubNote != null) { githubNote.Text = L.T("Checking GitHub…"); githubNote.ForeColor = Theme.DialogText; }
            string flavour = GitHub.Flavour(LarpBuildChoice);
            string build = pkg.BuildInfo();
            string repo = LarpRepo;
            bool sourceChanged = LarpSourceChanged;
            bool withDarner = darner;
            Darner.Offer darnerFound = null;
            System.Threading.Tasks.Task.Run(() =>
            {
                if (!manual) GitHub.ClearDownloads(); // what an earlier update left
                string error = null;
                GitHub.LarpOffer larp = null;
                GitHub.Release ign = null; GitHub.Asset ignAsset = null; Version ignV = null;
                try { ign = GitHub.FindIgnition(GitHub.Releases(GitHub.IgnitionRepo, manual), GitHub.IgnitionVersion, out ignV, out ignAsset); }
                catch (Exception ex) { error = "Ignition: " + ex.Message; }
                if (withDarner)
                {
                    // Darner is the layer: its releases instead of larp's
                    try { darnerFound = FindDarnerUpdate(manual); }
                    catch (Exception ex)
                    {
                        if (error != null && error == "Ignition: " + ex.Message) error = ex.Message;
                        else error = (error == null ? "" : error + "\n") + "Darner: " + ex.Message;
                    }
                    return Tuple.Create(larp, ign, ignAsset, ignV, error);
                }
                try
                {
                    // a fork of larp without a BUILD.txt is installed. From a zip: no larp update on its own, only when
                    // asked (Check now), as a switch back. From its own GitHub repository (chosen at the first start or in
                    // Settings): its releases, a new one being a zip of another name than the one installed.
                    bool fork = PackageUpdate.ForkName(build) != null;
                    bool forkRepo = fork && !sourceChanged && !repo.Equals(GitHub.DefaultLarpRepo, StringComparison.OrdinalIgnoreCase);
                    if (fork && !forkRepo && !manual) return Tuple.Create(larp, ign, ignAsset, ignV, error);
                    Version mine = PackageUpdate.LarpVersion(build);
                    if (sourceChanged || fork) mine = null; // another build of larp: its newest release, as a FULL install
                    larp = GitHub.FindLarp(GitHub.Releases(repo, manual), flavour, mine, sourceChanged || fork ? null : PackageUpdate.LarpFlavour(build));
                    if (larp != null) larp.Repo = repo;
                    if (larp != null && forkRepo)
                    {
                        // the zip named as the one installed (DelusionFix8GB.zip, not DelusionFix.zip), versions aside
                        string Shape(string n) => Regex.Replace(n ?? "", @"[\d.]+", "#").ToLowerInvariant();
                        string mineZip = PackageUpdate.ForkZip(build);
                        var same = larp.Release.Assets.FirstOrDefault(a => Shape(a.Name) == Shape(mineZip));
                        if (same != null) larp.Asset = same;
                        // the release installed: by version where the fork's line and the release's tag both give one,
                        // else by the zip's name
                        Version fv = PackageUpdate.ForkVersion(build), tv = PackageUpdate.ParseVersion(larp.Release.Tag);
                        if (fv != null && tv != null ? PackageUpdate.Compare(tv, fv) <= 0
                                                     : string.Equals(mineZip, larp.Asset?.Name, StringComparison.OrdinalIgnoreCase))
                            larp = null;
                    }
                    if (larp != null && !sourceChanged && !fork)
                    {
                        bool newer;
                        if (mine != null) newer = larp.Version > mine || larp.Version == mine && PackageUpdate.LarpFlavour(build) is string f && f != larp.Flavour;
                        else
                        {
                            // an older build names no version, only when it was built
                            var at = PackageUpdate.BuiltAt(build);
                            newer = !at.HasValue || larp.Release.Published.ToLocalTime() > at.Value.AddHours(2);
                        }
                        if (!newer) larp = null;
                    }
                }
                catch (Exception ex)
                {
                    // the same answer for both (GitHub's limit) is said once
                    if (error != null && error == "Ignition: " + ex.Message) error = ex.Message;
                    else error = (error == null ? "" : error + "\n") + "larp: " + ex.Message;
                }
                return Tuple.Create(larp, ign, ignAsset, ignV, error);
            }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        githubChecking = false;
                        var (larp, ign, ignAsset, ignV, error) = t.Result;
                        if (error != null) Log("GitHub update check: " + error.Replace("\n", "; "));
                        var ini = Package.ReadIni(pkg.LauncherIni);
                        bool skipped(string key, Version v) => !manual && ini.TryGetValue(key, out string s) && s == v.ToString();
                        larpOffer = larp != null && !skipped("skip_larp", larp.Version) ? larp : null;
                        lastLarpOffer = larpOffer;
                        darnerOffer = darnerFound != null && !skipped("skip_darner", darnerFound.Version) ? darnerFound : null;
                        lastDarnerOffer = darnerOffer;
                        bool layerNew = withDarner ? darnerOffer != null : larpOffer != null;
                        lastCheckOk = error == null || error.StartsWith("Ignition:") && (withDarner ? darnerFound != null : larp != null);
                        UpdateShellState();
                        if (ign != null && !skipped("skip_ignition", ignV)) { ignitionOffer = ign; ignitionAsset = ignAsset; ignitionVersion = ignV; }
                        else ignitionOffer = null;
                        if (manual && githubNote != null)
                        {
                            string layer = withDarner ? "Darner" : "larp";
                            if (error != null) { githubNote.Text = L.T("Couldn't reach GitHub.") + " " + error; githubNote.ForeColor = Theme.Bad; }
                            else if (!layerNew && ignitionOffer == null)
                            {
                                githubNote.Text = "Up to date: Ignition " + GitHub.IgnitionVersionText + ", "
                                                + (withDarner ? Darner.Describe(pkg) : "larp " + (PackageUpdate.Describe(build) ?? "(unknown build)")) + ".";
                                githubNote.ForeColor = Theme.Good;
                            }
                            else { githubNote.Text = "Found " + (ignitionOffer != null ? "a new Ignition" + (layerNew ? " and " : "") : "") + (layerNew ? "a new " + layer : "") + "."; githubNote.ForeColor = Theme.Good; }
                        }
                        OfferGitHubUpdates();
                    }));
                }
                catch { }
            });
        }

        /// <summary>Asks about what the GitHub check found: Ignition first (it restarts), then larp. Waits for a quiet
        /// moment: not during the opening, a game or another prompt.</summary>
        void OfferGitHubUpdates()
        {
            if (IsDisposed || ignitionOffer == null && larpOffer == null && darnerOffer == null) return;
            if (githubRetry == null)
            {
                githubRetry = new Timer { Interval = 2000 };
                githubRetry.Tick += (s, e) => { githubRetry.Stop(); OfferGitHubUpdates(); };
            }
            if (updating || intro != null || game != null && !game.HasExited || OwnedForms.Length > 0
                || !ContainsFocus && Form.ActiveForm != null && Form.ActiveForm != this && Form.ActiveForm.Modal)
            {
                githubRetry.Start();
                return;
            }
            string mb(long bytes) => bytes > 0 ? " (" + Math.Max(1, (int)Math.Round(bytes / 1048576.0)) + " MB)" : "";

            if (ignitionOffer != null)
            {
                var rel = ignitionOffer; var asset = ignitionAsset; var v = ignitionVersion;
                ignitionOffer = null;
                string notes = Tools.PlainNotes(rel.Body);
                int a = Dialog.Show(this, L.F("Ignition {0} is out", GitHub.VersionText(v)),
                    L.F("You have {0}. Ignition downloads the new launcher from GitHub{1}, replaces this one with it and starts it. Your settings stay as they are.",
                        GitHub.IgnitionVersionText, mb(asset.Size))
                    + (notes != null ? "\n\n" + L.T("What's new:") + "\n" + notes : ""),
                    new[] { L.T("Skip this version"), L.T("Not now"), L.T("Update and restart") }, primary: 2, cancel: 1);
                if (a == 0) RememberSkip("skip_ignition", v);
                if (a == 2) { UpdateIgnition(v, asset); return; }
            }
            if (larpOffer != null)
            {
                var o = larpOffer;
                larpOffer = null;
                string mine = PackageUpdate.Describe(pkg.BuildInfo()) ?? L.T("unknown");
                string notes = Tools.PlainNotes(o.Release.Body);
                bool chosen = LarpBuildChoice != "auto";
                int a = Dialog.Show(this, L.F("larp {0} is out", o.Describe),
                    L.F("Yours: {0}\nNew: {1}, released {2}", mine, o.Describe, o.Release.Published.ToLocalTime().ToString("d MMM yyyy", L.Culture))
                    + (o.Flavour == "amd" ? "\n\n" + (chosen ? L.T("This is larp's AMD build (chosen in Settings), which larp publishes as a test version.")
                                                             : L.T("Your PC has an AMD graphics card, so this is larp's AMD build, which larp publishes as a test version.")) : "")
                    + (notes != null ? "\n\n" + L.T("What's new:") + "\n" + notes : "")
                    + "\n\n" + L.F("Ignition downloads {0}{1} from larp's GitHub releases and installs it. It backs up your saves first and keeps your settings, options and game folder.",
                        o.Asset.Name, mb(o.Asset.Size))
                    + (GitHub.CommunityNote(LarpRepo) is string community ? "\n\n" + community : ""),
                    new[] { L.T("Skip this version"), L.T("Not now"), L.T("Download and update") }, primary: 2, cancel: 1);
                if (a == 0) RememberSkip("skip_larp", o.Version);
                if (a == 2) UpdateLarp(o);
            }
            if (darnerOffer != null)
            {
                var o = darnerOffer;
                darnerOffer = null;
                OfferDarnerUpdate(o);
            }
        }

        void RememberSkip(string key, Version v)
        {
            try { Package.WriteIni(pkg.LauncherIni, new Dictionary<string, string> { [key] = v.ToString() }); }
            catch (Exception ex) { Log("launcher.ini: " + ex.Message); }
        }

        /// <summary>Downloads an asset with its progress on the Play page; then <paramref name="then"/> on the UI thread
        /// with the file, or the error.</summary>
        void DownloadAsset(string what, GitHub.Asset asset, Action<string> then)
        {
            updating = true;
            UpdatePresence();
            playButton.Enabled = false;
            consoleBox.Enabled = false;
            SetStatus(L.F("Downloading {0}…", what), Color.FromArgb(220, 220, 220));
            Action<double> progress = p => { try { BeginInvoke((Action)(() => SetStatus(L.F("Downloading {0}…", what) + "  " + (int)(p * 100) + "%", Color.FromArgb(220, 220, 220)))); } catch { } };
            System.Threading.Tasks.Task.Run(() => GitHub.Download(asset, progress, System.Threading.CancellationToken.None)).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        updating = false;
                        UpdatePresence();
                        playButton.Enabled = true;
                        consoleBox.Enabled = true;
                        if (t.IsFaulted)
                        {
                            var ex = t.Exception.GetBaseException();
                            Log("download failed: " + ex);
                            SetStatus(L.T("The download failed; nothing was changed."), Theme.Bad);
                            Dialog.Show(this, L.T("Download failed"), L.T("Nothing was changed.") + "\n\n" + ex.Message);
                            LayerInstallEnded(false);
                            return;
                        }
                        then(t.Result);
                        if (!updating) LayerInstallEnded(false); // nothing was installed after all
                    }));
                }
                catch { }
            });
        }

        /// <summary>Downloads and installs a larp release; false when it wasn't started (the community larp declined).</summary>
        bool UpdateLarp(GitHub.LarpOffer o)
        {
            // the community larp: asked again, with a wait, and pointed at the official build
            if (GitHub.CommunityNote(o.Repo ?? LarpRepo) != null && !GitHub.ConfirmCommunityLarp(this, update: File.Exists(pkg.LarpExe), repo: o.Repo ?? LarpRepo)) return false;
            lastLarpOffer = null;
            UpdateShellState();
            DownloadAsset("larp " + o.Describe, o.Asset, file =>
            {
                PackageUpdate u;
                try { u = PackageUpdate.Read(file); }
                catch (Exception ex) { u = null; Log("downloaded zip: " + ex.Message); }
                if (u == null)
                {
                    try { File.Delete(file); } catch { }
                    SetStatus(L.T("The download isn't a larp package, so Ignition didn't change anything."), Theme.Bad);
                    return;
                }
                u.KeepZip = true; // it is in the downloads folder, deleted here instead of going to the Recycle Bin
                installingFrom = o.Repo;
                ApplyUpdate(u, () => { try { File.Delete(file); } catch { } });
            });
            return true;
        }

        void UpdateIgnition(Version v, GitHub.Asset asset)
        {
            DownloadAsset("Ignition " + GitHub.VersionText(v), asset, file =>
            {
                string exe;
                try { exe = GitHub.ReplaceLauncher(file); }
                catch (Exception ex)
                {
                    Log("launcher update failed: " + ex);
                    SetStatus(L.T("The launcher update failed, and nothing changed."), Theme.Bad);
                    Dialog.Show(this, L.T("Update failed"), "Nothing was changed.\n\n" + ex.Message);
                    return;
                }
                try { File.Delete(file); } catch { }
                try { if (Package.IsGameDir(gameDirBox.Text.Trim())) SaveSettings(); } catch { }
                try
                {
                    Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe) });
                    Close();
                }
                catch (Exception ex) { SetStatus("Updated; start the launcher again to use it. (" + ex.Message + ")", Theme.Good); }
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (restartWait != null)
            {
                // between two darner.exe of F1's restart: the next one runs on its own (its output isn't Ignition's)
                restartWait.Dispose(); restartWait = null;
                AddPlayTime();
                game?.Dispose(); game = null;
            }
            if (game != null && !game.HasExited)
            {
                // The game's output runs through the launcher, so it cannot outlive it.
                if (closeWhenGameEnds) { e.Cancel = true; return; } // already closing the game, then the launcher
                if (Dialog.Show(this, L.T("Close the launcher?"), L.T("The game is still running, and closing the launcher stops it. You lose any progress since your last save."),
                        new[] { L.T("Cancel"), L.T("Stop and close") }) != 1) { e.Cancel = true; return; }
                // the game is closed gently first, so its compiled pipelines are kept; the launcher closes when it has ended
                e.Cancel = true;
                closeWhenGameEnds = true;
                if (stopTimer == null) CloseGameGently();
                return;
            }
            else
            {
                try { if (Package.IsGameDir(gameDirBox.Text.Trim())) SaveSettings(); } catch { }
            }
            QuitHotkey.Stop();
            HiddenCursor.Stop();
            presence?.Dispose(); presence = null;
            HideTray();
            base.OnFormClosing(e);
        }
    }
}
