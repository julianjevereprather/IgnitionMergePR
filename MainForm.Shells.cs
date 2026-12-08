// The designs with an arrangement of their own (Design.Shell): the same controls as the classic window, placed
// differently, with panels drawn on the picture under them (HeroPanel.Plate) and a few pieces only they show.
//
//   showcase   a dark top bar (the name, the tabs as pills, the game's state), the picture full width, the title and
//              what's new on the left, a play card bottom right, quick-access cards beside it and a footer bar
//   dashboard  a top bar (the name, the game, the tabs as small capitals), the picture inside a rounded card with
//              Play at its foot, a status column on the right, shortcut posters under the card
//   library    a black icon rail on the left, a big heading, the picture as a rounded banner with Play on it, and
//              shortcut posters on the page
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Ignition
{
    sealed partial class MainForm
    {
        static string ShellKind => Design.Current.Shell;
        static bool Shelled => ShellKind != "classic";

        BrandMark brand;
        Chip statusChip, newsChip, stateChip;
        SegmentSwitch consoleSwitch;
        OverlayLabel optionsLink, buildLine, lastCaption, lastValue, buildCaption, buildValue, folderCaption, sectionLabel,
                     footRight, headKicker, headTitle, gameName, panelTitle, updatesTitle, updatesText, checkLink;
        GitHub.LarpOffer lastLarpOffer; // what the last GitHub check found, for the "new" chip
        bool? lastCheckOk;               // null: not checked (yet)
        Control[] shellPlay = new Control[0], shellChrome = new Control[0], shellUnused = new Control[0];

        static readonly Font StatValueFont = Theme.Pick("Text Bold", 10.5f);
        static readonly Font PanelTitleFont = Theme.Pick("Display Bold", 12f);

        /// <summary>Before the tabs and window buttons are made: their look for this design.</summary>
        void PrepareShell()
        {
            switch (ShellKind)
            {
                case "showcase": TabButton.Look = TabButton.TabLook.Pill; break;
                case "dashboard": TabButton.Look = TabButton.TabLook.Underline; CaptionButton.Ink = Theme.Heading; break;
                case "library": TabButton.Look = TabButton.TabLook.Rail; CaptionButton.Ink = Theme.Heading; break;
            }
        }

        int tilePictures; // which loading of the tiles' pictures is the latest

        /// <summary>Each shortcut tile's own still picture, which stays while the big picture changes: the pictures in the
        /// backgrounds folder spread over the tiles (one each while there are enough), else parts of background.jpg.
        /// Read and scaled down on another thread.</summary>
        void LoadTilePictures()
        {
            if (!Shelled || tiles == null) return;
            if (!IsHandleCreated) // the pictures are handed over with BeginInvoke, which needs the window
            {
                EventHandler once = null;
                once = (s, e) => { HandleCreated -= once; LoadTilePictures(); };
                HandleCreated += once;
                return;
            }
            int run = ++tilePictures;
            var slides = pkg.SlideshowFiles();
            string single = slides.Length == 0 ? pkg.BackgroundFile : null;
            int n = tiles.Length;
            float cardZoom = ShellKind == "showcase" ? 2.2f : 1.5f;
            System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < n; i++)
                {
                    string file = slides.Length > 0 ? slides[i * slides.Length / n] : single;
                    bool own = slides.Length >= n;                     // a picture of its own: shown nearly whole
                    Image img = null;
                    if (file != null)
                        using (var full = Theme.LoadImage(file))
                            if (full != null)
                            {
                                float scale = Math.Min(1f, 900f / full.Width);
                                var small = new Bitmap(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
                                using (var g = Graphics.FromImage(small))
                                {
                                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                    g.DrawImage(full, 0, 0, small.Width, small.Height);
                                }
                                img = small;
                            }
                    int at = i; float z = own ? 1.15f : cardZoom;
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (run != tilePictures || tiles[at].IsDisposed) { img?.Dispose(); return; }
                            tiles[at].SetPicture(img, z);
                        }));
                    }
                    catch { img?.Dispose(); return; } // the window has closed
                }
            });
        }

        OverlayLabel ShellLabel(Font f, Color c, string text = "") => new OverlayLabel(f, c) { Text = text };

        /// <summary>After the classic controls are made: the design's own pieces, and the shared ones set up for it.</summary>
        void BuildShell()
        {
            if (!Shelled) return;
            string shell = ShellKind;
            sidebar.Visible = false;
            tabPlay.Glyph = ""; tabSettings.Glyph = ""; tabLog.Glyph = ""; tabCrash.Glyph = ""; tabMods.Glyph = ""; tabPrs.Glyph = ""; tabSaves.Glyph = "";

            brand = new BrandMark { MarkOnly = shell == "library" };
            if (shell == "dashboard") brand.Ink = Theme.Heading;
            statusChip = new Chip();
            newsChip = new Chip();
            newsChip.Click += (s, e) =>
            {
                if (darner ? lastDarnerOffer == null : lastLarpOffer == null) return;
                if (darner) darnerOffer = lastDarnerOffer; else larpOffer = lastLarpOffer;
                OfferGitHubUpdates();
            };
            stateChip = new Chip();
            if (shell == "library")
            {
                stateChip.Fill = Theme.Accent; stateChip.Line = Color.Transparent; stateChip.Ink = Theme.OnAccent;
            }
            consoleSwitch = new SegmentSwitch("Xbox Series X", "Xbox Series S");
            consoleSwitch.Changed += (s, e) => { consoleBox.SelectedIndex = consoleSwitch.Index; SetConsole(consoleSwitch.Index == 1); };
            consoleBox.SelectedChanged += (s, e) => consoleSwitch.Index = consoleBox.SelectedIndex;
            consoleSwitch.Index = consoleBox.SelectedIndex; // the console read from the settings before the shell was built

            var soft = Color.FromArgb(168, 168, 174);
            bool onSurface = shell == "dashboard"; // the status column: the design's own surface, not the picture
            var capColor = onSurface ? Theme.Label : soft;
            optionsLink = new OverlayLabel(Theme.Small, soft) { Text = L.T("Launch options") + "  ›", Link = true, Cursor = Cursors.Hand };
            optionsLink.Click += (s, e) => ShowPlayMenu(optionsLink);
            buildLine = ShellLabel(Theme.Small, Theme.PictureGood);
            lastCaption = ShellLabel(Theme.Section, capColor, Theme.Case(L.T("LAST PLAYED")));
            lastValue = ShellLabel(StatValueFont, onSurface ? Theme.Text : Theme.OnPicture);
            buildCaption = ShellLabel(Theme.Section, capColor, Theme.Case(darner ? L.T("TRANSLATION LAYER") : L.T("LARP BUILD")));
            buildValue = ShellLabel(StatValueFont, Theme.Text);
            folderCaption = ShellLabel(Theme.Section, capColor, Theme.Case(L.T("GAME FOLDER")));
            sectionLabel = ShellLabel(shell == "showcase" ? Theme.Section : PanelTitleFont, shell == "showcase" ? soft : Theme.Heading,
                                      shell == "showcase" ? Theme.Case(L.T("QUICK ACCESS")) : shell == "library" ? L.T("Your shortcuts") : L.T("Shortcuts"));
            footRight = ShellLabel(Theme.Small, Color.FromArgb(130, 130, 136), "Ignition v" + GitHub.IgnitionVersionText + "  ·  " + L.T("Changelog"));
            // the showcase has no room for a fifth tile: its version line opens the changelog
            footRight.Link = true; footRight.Cursor = Cursors.Hand;
            footRight.Click += (s, e) => OpenChangelog();
            headKicker = ShellLabel(Theme.Section, Theme.Accent, Theme.Case("IGNITION LAUNCHER"));
            headTitle = ShellLabel(Theme.Display(30f), Theme.Heading);
            gameName = ShellLabel(Theme.BodyBold, Theme.Accent, "Grand Theft Auto VI");
            panelTitle = ShellLabel(PanelTitleFont, Theme.Heading, L.T("Status"));
            updatesTitle = ShellLabel(PanelTitleFont, Theme.Heading, L.T("Updates"));
            updatesText = ShellLabel(Theme.Body, Theme.DialogText);
            checkLink = new OverlayLabel(Theme.BodyBold, Theme.Accent) { Text = L.T("Check now") + "  →", Link = true, Cursor = Cursors.Hand };
            checkLink.Click += (s, e) => { lastCheckOk = null; StartGitHubCheck(manual: true); UpdateShellState(); };

            // the play time: small, as one of the figures, not the classic page's big line
            playtimeCaption.ForeColor = capColor;
            playtimeValue.Font = StatValueFont;
            if (onSurface) playtimeValue.ForeColor = Theme.Text;
            if (heroTitle.Picture == null) heroTitle.Font = shell == "showcase" ? Theme.Pick("Display Black", 64f) : Theme.Display(64f);

            // the shortcut tiles: a short title, a line under it, and a crop of the picture as their art
            var looks = shell == "showcase" ? Tile.TileLook.Card : Tile.TileLook.Poster;
            string[] kickers = new[] { L.T("LAUNCHER"), L.T("LAST RUN"), L.T("SAVES"), L.T("FILES"), L.T("IGNITION") }.Select(Theme.Case).ToArray();
            string[] titles = { L.T("Settings"), L.T("Log"), L.T("Saves"), L.T("Game folder"), L.T("Changelog") };
            string[] subs = { "", L.T("The game's output from the last run"), L.T("Open the game's data folder"), L.T("Open it in Explorer"), L.T("What changed in each version") };
            float[] focus = { 0.1f, 0.3f, 0.5f, 0.7f, 0.9f };
            for (int i = 0; i < tiles.Length; i++)
            {
                var t = tiles[i];
                t.Look = looks; t.OnSurface = onSurface; t.Kicker = kickers[i]; t.Title = titles[i]; t.Sub = subs[i]; t.Focus = focus[i];
            }

            // what each design shows: always (chrome), on the Play page only, and the classic pieces it leaves out
            var chrome = new List<Control> { brand };
            List<Control> play;
            var unused = new List<Control>();
            switch (shell)
            {
                case "showcase":
                    chrome.AddRange(new Control[] { statusChip, footRight, heroFolder });
                    play = new List<Control> { optionsLink, buildLine, lastCaption, lastValue, sectionLabel, newsChip, consoleSwitch };
                    unused.Add(consoleBox);
                    break;
                case "dashboard":
                    chrome.Add(gameName);
                    play = new List<Control> { buildCaption, buildValue, lastCaption, lastValue, folderCaption, sectionLabel, panelTitle,
                                               updatesTitle, updatesText, checkLink, newsChip, stateChip };
                    break;
                default:
                    chrome.AddRange(new Control[] { headKicker, headTitle });
                    play = new List<Control> { stateChip, sectionLabel };
                    break;
            }
            shellChrome = chrome.ToArray();
            shellPlay = play.ToArray();
            shellUnused = unused.ToArray();
            foreach (var c in shellUnused) c.Visible = false;
            hero.Controls.AddRange(shellChrome.Where(c => c != heroFolder).ToArray());
            hero.Controls.AddRange(shellPlay);
            heroTitle.SendToBack();
            UpdateShellState();
        }

        /// <summary>The figures and words the design's own pieces show: the game's state, the build, what's new, when it
        /// was last played. Called when any of them may have changed.</summary>
        void UpdateShellState()
        {
            if (!Shelled || brand == null || gameDirBox == null) return;
            bool ok = Package.IsGameDir(gameDirBox.Text.Trim()), running = game != null;
            statusChip.Text = running ? L.T("Playing now") : ok ? L.T("Ready to play") : L.T("No game folder");
            statusChip.Dot = running ? Theme.Accent : ok ? Theme.PictureGood : Theme.PictureBad;
            if (ShellKind == "library")
                stateChip.Text = running ? L.T("Playing now") : TotalPlaySeconds() > 0 ? L.T("Continue playing") : L.T("Ready to play");
            else { stateChip.Text = ok ? L.T("Installed") : L.T("No game folder"); stateChip.Dot = ok ? Theme.PictureGood : Theme.PictureBad; }

            string build = LayerBuildText();
            string news = darner ? (lastDarnerOffer != null ? L.F("Darner {0} is out", lastDarnerOffer.Tag) : null)
                                 : (lastLarpOffer != null ? L.F("larp {0} is out", lastLarpOffer.Describe) : null);
            var o = news;
            if (o != null) { newsChip.Badge = Theme.Case(L.T("NEW")); newsChip.Text = news; newsChip.Clickable = true; }
            else { newsChip.Badge = ShellKind == "showcase" ? LayerName : null; newsChip.Text = build; newsChip.Clickable = false; }
            buildLine.Text = "●  " + build + (o != null ? "  ·  " + L.T("Update available") : lastCheckOk == true ? "  ·  " + L.T("Up to date") : "");
            buildLine.ForeColor = o != null ? Theme.Accent : Theme.PictureGood;
            buildValue.Text = build;
            lastValue.Text = LastPlayedText();
            updatesText.Text = o != null ? news
                             : lastCheckOk == true ? L.T("Up to date") + ": " + build
                             : lastCheckOk == false ? L.T("Couldn't reach GitHub.")
                             : githubChecking ? L.T("Checking GitHub…") : build;
            tileSettings.Sub = heroSub.Text;
            if (crashCard != null) LayoutHero();
        }

        /// <summary>The layer's version, short: "larp v1.2", "Darner v2026.12.04.01".</summary>
        string LayerBuildText()
        {
            if (darner) return Darner.Describe(pkg);
            string b = pkg.BuildInfo();
            var v = PackageUpdate.LarpVersion(b);
            if (v != null) return "larp v" + v;
            var at = PackageUpdate.BuiltAt(b);
            return at.HasValue ? "larp · " + at.Value.ToString("d MMM yyyy", L.Culture) : "larp";
        }

        string LastPlayedText()
        {
            if (game != null) return L.T("Now");
            var ini = Package.ReadIni(pkg.LauncherIni);
            if (!ini.TryGetValue("last_session", out string s) || s.Length < 16
                || !DateTime.TryParseExact(s.Substring(0, 16), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                return L.T("Never");
            string time = at.ToString("HH:mm", L.Culture);
            if (at.Date == DateTime.Today) return L.F("Today, {0}", time);
            if (at.Date == DateTime.Today.AddDays(-1)) return L.F("Yesterday, {0}", time);
            return at.ToString("d MMM, HH:mm", L.Culture);
        }

        // ---------------------------------------------------------------- layout

        void Place(Graphics g, OverlayLabel l, int x, int y, int maxW)
        {
            var s = l.Measure(g, Math.Max(1, maxW));
            l.Bounds = new Rectangle(x, y, Math.Min(s.Width, maxW), s.Height);
        }

        void PlaceRight(Graphics g, OverlayLabel l, int right, int y, int maxW)
        {
            var s = l.Measure(g, Math.Max(1, maxW));
            int w = Math.Min(s.Width, maxW);
            l.Bounds = new Rectangle(right - w, y, w, s.Height);
        }

        void PlaceChip(Graphics g, Chip c, int x, int y)
        {
            var s = c.Preferred(g);
            c.Bounds = new Rectangle(x, y, s.Width, s.Height);
        }

        /// <summary>The game's logo (or "larp") at <paramref name="h"/> high, no wider than <paramref name="maxW"/>.</summary>
        void PlaceTitle(Graphics g, int x, int y, int h, int maxW)
        {
            if (heroTitle.Picture != null)
            {
                var ps = heroTitle.PictureSize(h);
                if (ps.Width > maxW) ps = heroTitle.PictureSize(Math.Max(1, h * maxW / ps.Width));
                heroTitle.Bounds = new Rectangle(x, y, ps.Width, ps.Height);
            }
            else
            {
                var ts = heroTitle.Measure(g, maxW);
                heroTitle.Bounds = new Rectangle(x - Z(4), y, ts.Width, ts.Height);
            }
        }

        static readonly Control[] none = new Control[0];

        /// <summary>The controls shown on the Play page only (hidden while a card is open).</summary>
        Control[] PlayControls
        {
            get
            {
                var classic = new Control[] { heroTitle, heroSub, playButton, consoleBox, heroStatus, heroFolder, playtimeCaption, playtimeValue };
                if (!Shelled) return classic;
                return classic.Concat(shellPlay).Where(c => !shellChrome.Contains(c) && !shellUnused.Contains(c)).ToArray();
            }
        }

        static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));

        /// <summary>Lays the design out; returns where the Settings, Log and Crash cards go.</summary>
        Rectangle LayoutShell(Graphics g, int W, int H)
        {
            bool play = currentPage == null || currentPage == tabPlay;
            var plates = new List<HeroPanel.Plate>();
            foreach (var t in tiles) t.Visible = false;
            arrowPrev.Visible = arrowNext.Visible = false;
            menuButton.Visible = false; // the Play page's layouts show it where they want it
            Rectangle cards;
            switch (ShellKind)
            {
                case "showcase": cards = LayoutShowcase(g, W, H, plates, play); break;
                case "dashboard": cards = LayoutDashboard(g, W, H, plates, play); break;
                default: cards = LayoutLibrary(g, W, H, plates, play); break;
            }
            hero.SetPlates(plates);
            return cards;
        }

        void CaptionButtons(int W, int y, int bw, int bh, int right)
        {
            btnClose.Bounds = new Rectangle(W - right - bw, y, bw, bh);
            btnMax.Bounds = new Rectangle(btnClose.Left - bw, y, bw, bh);
            btnMin.Bounds = new Rectangle(btnMax.Left - bw, y, bw, bh);
        }

        Rectangle LayoutShowcase(Graphics g, int W, int H, List<HeroPanel.Plate> plates, bool play)
        {
            int topH = Z(60), footH = Z(36);
            var line = Color.FromArgb(30, 255, 255, 255);
            plates.Add(new HeroPanel.Plate { R = new RectangleF(0, 0, W, topH), Fill = Color.FromArgb(178, 9, 9, 11) });
            plates.Add(new HeroPanel.Plate { R = new RectangleF(0, topH - 1, W, 1), Fill = line });
            plates.Add(new HeroPanel.Plate { R = new RectangleF(0, H - footH, W, footH), Fill = Color.FromArgb(210, 9, 9, 11) });
            plates.Add(new HeroPanel.Plate { R = new RectangleF(0, H - footH, W, 1), Fill = line });

            // the top bar: the name, the tabs, the game's state and the window buttons
            CaptionButtons(W, (topH - Z(30)) / 2, Z(38), Z(30), Z(10));
            brand.Height = Z(34);
            brand.Bounds = new Rectangle(Z(22), (topH - Z(34)) / 2, brand.PreferredWidth(g), Z(34));
            int x = brand.Right + Z(30);
            foreach (var t in TabOrder)
            {
                var sz = t.Preferred(g);
                t.Bounds = new Rectangle(x, (topH - sz.Height) / 2, sz.Width, sz.Height);
                x += sz.Width + Z(4);
            }
            var cs = statusChip.Preferred(g);
            statusChip.Bounds = new Rectangle(btnMin.Left - Z(16) - cs.Width, (topH - cs.Height) / 2, cs.Width, cs.Height);

            // the footer: the game folder, and Ignition's version
            int fy = H - footH;
            var fs = heroFolder.Measure(g, W * 2 / 3);
            heroFolder.Bounds = new Rectangle(Z(22), fy + (footH - fs.Height) / 2, Math.Min(fs.Width, W * 2 / 3), fs.Height);
            var vs = footRight.Measure(g, W / 3);
            footRight.Bounds = new Rectangle(W - Z(22) - vs.Width, fy + (footH - vs.Height) / 2, vs.Width, vs.Height);

            var cards = new Rectangle(Z(40), topH + Z(24), Math.Max(Z(200), W - Z(80)), Math.Max(Z(200), fy - Z(24) - topH - Z(24)));
            if (!play) return cards;

            // the play card, bottom right: the console, Play, the build and the options, then two figures
            int pad = Z(22), cw = Z(392);
            int ch = pad + Z(40) + Z(14) + Z(64) + Z(14) + Z(20) + Z(14) + 1 + Z(14) + Z(44) + pad;
            int cx = W - Z(36) - cw, cy = fy - Z(28) - ch;
            plates.Add(new HeroPanel.Plate { R = new RectangleF(cx, cy, cw, ch), Radius = Z(16), Fill = Color.FromArgb(224, 14, 14, 16), Line = Color.FromArgb(40, 255, 255, 255) });
            int ix = cx + pad, iw = cw - pad * 2, y = cy + pad;
            consoleSwitch.Bounds = new Rectangle(ix, y, iw, Z(40));
            y += Z(40) + Z(14);
            playButton.Bounds = new Rectangle(ix, y, iw, Z(64));
            menuButton.Visible = false;
            y += Z(64) + Z(14);
            var os = optionsLink.Measure(g, iw / 2);
            optionsLink.Bounds = new Rectangle(ix + iw - os.Width, y + (Z(20) - os.Height) / 2, os.Width, os.Height);
            Place(g, buildLine, ix, y + (Z(20) - buildLine.Measure(g, iw).Height) / 2, iw - os.Width - Z(12));
            y += Z(20) + Z(14);
            plates.Add(new HeroPanel.Plate { R = new RectangleF(ix, y, iw, 1), Fill = Color.FromArgb(34, 255, 255, 255) });
            y += 1 + Z(14);
            int half = iw / 2;
            Place(g, lastCaption, ix, y, half - Z(8));
            Place(g, lastValue, ix, lastCaption.Bottom + Z(4), half - Z(8));
            Place(g, playtimeCaption, ix + half, y, half);
            Place(g, playtimeValue, ix + half, playtimeCaption.Bottom + Z(4), half);

            // the left: the title, what's new, the settings line and the state
            int left = Z(56), colW = Math.Max(Z(200), Math.Min(Z(560), cx - left - Z(40)));
            int titleH = Clamp((int)(H * 0.22f), Z(110), Z(190));
            int ty = topH + Clamp((H - Z(800)) / 3 + Z(56), Z(32), Z(200));
            PlaceTitle(g, left, ty, titleH, colW);
            y = heroTitle.Bottom + Z(20);
            PlaceChip(g, newsChip, left, y);
            y = newsChip.Bottom + Z(16);
            Place(g, heroSub, left, y, colW);
            Place(g, heroStatus, left, heroSub.Bottom + Z(6), colW);

            // quick access: shortcut cards along the bottom, beside the play card
            int gap = Z(14), tileH = Z(96), rowLeft = Z(36);
            int avail = cx - Z(24) - rowLeft;
            int n = Clamp((avail + gap) / (Z(228) + gap), 1, tiles.Length);
            int tw = (avail - gap * (n - 1)) / n, tyTop = fy - Z(28) - tileH;
            Place(g, sectionLabel, rowLeft + Z(2), tyTop - Z(26), avail);
            bool room = heroStatus.Bottom < sectionLabel.Top - Z(10) && avail > Z(150);
            sectionLabel.Visible = room;
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i].Visible = room && i < n;
                if (i < n) tiles[i].Bounds = new Rectangle(rowLeft + i * (tw + gap), tyTop, tw, tileH);
            }
            return cards;
        }

        Rectangle LayoutDashboard(Graphics g, int W, int H, List<HeroPanel.Plate> plates, bool play)
        {
            int m = Z(24), topH = Z(66), rightW = Z(300), gap = Z(20);

            // the top bar: the name, the game, the tabs and the window buttons, on the window's own color
            CaptionButtons(W, (topH - Z(30)) / 2, Z(38), Z(30), Z(10));
            brand.Height = Z(34);
            brand.Bounds = new Rectangle(m, (topH - Z(34)) / 2, brand.PreferredWidth(g), Z(34));
            var gs = gameName.Measure(g, W / 3);
            gameName.Bounds = new Rectangle(brand.Right + Z(40), (topH - gs.Height) / 2, gs.Width, gs.Height);
            plates.Add(new HeroPanel.Plate { R = new RectangleF(gameName.Left, gameName.Bottom + Z(8), gs.Width, Z(2)), Fill = Theme.Accent });
            int x = btnMin.Left - Z(20);
            foreach (var t in TabOrder.Reverse())
            {
                var sz = t.Preferred(g);
                x -= sz.Width;
                t.Bounds = new Rectangle(x, (topH - sz.Height) / 2, sz.Width, sz.Height);
                x -= Z(18);
            }

            if (!play)
            {
                var frame = new Rectangle(m, topH, W - m * 2, H - topH - m);
                plates.Insert(0, new HeroPanel.Plate { R = frame, Radius = Z(18), Fill = Theme.Window, Outside = true });
                plates.Add(new HeroPanel.Plate { R = frame, Radius = Z(18), Fill = Color.FromArgb(120, 0, 0, 0) });
                return Rectangle.Inflate(frame, -Z(20), -Z(20));
            }

            // the picture's card, sized so the posters under it get what's left (within limits)
            int avail = H - topH - m, labelH = Z(30) + Z(12) + Z(20);
            int posterH = Clamp(avail - Z(390) - labelH, Z(120), Z(214));
            bool posters = avail - posterH - labelH >= Z(330);
            int cardH = posters ? avail - posterH - labelH : avail;
            var card = new Rectangle(m, topH, W - m * 2 - rightW - gap, cardH);
            plates.Add(new HeroPanel.Plate { R = card, Radius = Z(18), Fill = Theme.Window, Outside = true });
            plates.Add(new HeroPanel.Plate { R = card, Radius = Z(18), ShadeLeft = 210, ShadeBottom = 140 });

            int ix = card.X + Z(36), iw = Math.Max(Z(240), card.Width * 3 / 5), y = card.Y + Z(30);
            PlaceChip(g, stateChip, ix, y);
            PlaceChip(g, newsChip, stateChip.Right + Z(8), y);
            y = stateChip.Bottom + Z(16);
            PlaceTitle(g, ix, y, Clamp(cardH * 3 / 10, Z(70), Z(140)), iw);
            Place(g, heroSub, ix, heroTitle.Bottom + Z(12), iw);
            int by = card.Bottom - Z(28) - Z(52);
            playButton.Bounds = new Rectangle(ix, by, Z(196), Z(52));
            consoleBox.Bounds = new Rectangle(playButton.Right + Z(10), by, Z(210), Z(52));
            menuButton.Bounds = new Rectangle(consoleBox.Right + Z(10), by, Z(52), Z(52));
            menuButton.Visible = true;
            var ss = heroStatus.Measure(g, iw);
            heroStatus.Bounds = new Rectangle(ix, Math.Max(heroSub.Bottom + Z(8), by - Z(14) - ss.Height), Math.Min(ss.Width, iw), ss.Height);

            // the status column: the figures, then updates
            int rx = card.Right + gap, rw = W - m - rx, pad = Z(20), rin = rw - pad * 2;
            y = topH + pad;
            Place(g, panelTitle, rx + pad, y, rin);
            y = panelTitle.Bottom + Z(14);
            foreach (var (cap, val) in new[] { (playtimeCaption, playtimeValue), (lastCaption, lastValue), (buildCaption, buildValue), (folderCaption, heroFolder) })
            {
                Place(g, cap, rx + pad, y, rin);
                Place(g, val, rx + pad, cap.Bottom + Z(4), rin);
                y = val.Bottom + Z(14);
            }
            plates.Add(new HeroPanel.Plate { R = new RectangleF(rx, topH, rw, y - topH + Z(6)), Radius = Z(14), Fill = Theme.Dialog, Line = Theme.DialogLine });
            int uy = y + Z(6) + Z(16);
            Place(g, updatesTitle, rx + pad, uy + pad, rin);
            Place(g, updatesText, rx + pad, updatesTitle.Bottom + Z(10), rin);
            Place(g, checkLink, rx + pad, updatesText.Bottom + Z(12), rin);
            int uh = checkLink.Bottom + pad - uy;
            bool updates = uy + uh <= H - m;
            updatesTitle.Visible = updatesText.Visible = checkLink.Visible = updates;
            if (updates) plates.Add(new HeroPanel.Plate { R = new RectangleF(rx, uy, rw, uh), Radius = Z(14), Fill = Theme.Dialog, Line = Theme.DialogLine });

            // the shortcuts, as posters under the card
            sectionLabel.Visible = posters;
            if (posters)
            {
                Place(g, sectionLabel, m + Z(2), card.Bottom + Z(20), card.Width);
                int pg = Z(16), py = sectionLabel.Bottom + Z(12);
                int n = Clamp((card.Width + pg) / (Z(150) + pg), 1, tiles.Length);
                int tw = (card.Width - pg * (n - 1)) / n;
                for (int i = 0; i < n; i++)
                {
                    tiles[i].Visible = true;
                    tiles[i].Bounds = new Rectangle(m + i * (tw + pg), py, tw, H - m - py);
                }
            }
            var all = new Rectangle(m, topH, W - m * 2, H - topH - m);
            return Rectangle.Inflate(all, -Z(20), -Z(20));
        }

        Rectangle LayoutLibrary(Graphics g, int W, int H, List<HeroPanel.Plate> plates, bool play)
        {
            int railW = Z(72), lx = railW + Z(40), top = Z(118), rm = Z(40);

            CaptionButtons(W, 0, Z(38), Z(30), 0);
            brand.Bounds = new Rectangle((railW - Z(40)) / 2, Z(22), Z(40), Z(40));
            int ty = Z(104);
            foreach (var t in TabOrder)
            {
                var sz = t.Preferred(g);
                t.Bounds = new Rectangle((railW - sz.Width) / 2, ty, sz.Width, sz.Height);
                ty += sz.Height + Z(10);
            }
            Place(g, headKicker, lx + Z(2), Z(30), W - lx);
            headTitle.Text = Theme.Case(currentPage == null || currentPage == tabPlay ? L.T("LIBRARY") : currentPage.Label);
            Place(g, headTitle, lx, headKicker.Bottom, W - lx - Z(200));

            var cards = new Rectangle(lx, top, W - lx - rm, H - top - Z(36));
            if (!play)
            {
                plates.Add(new HeroPanel.Plate { R = RectangleF.Empty, Fill = Theme.Window, Outside = true });
                plates.Add(new HeroPanel.Plate { R = new RectangleF(0, 0, railW, H), Fill = Color.FromArgb(17, 17, 17) });
                return cards;
            }

            // the banner: the picture, with the game's state, title and Play on it
            int bh = Clamp((int)(H * 0.43f), Z(240), Z(350));
            var banner = new Rectangle(lx, top, W - lx - rm, bh);
            plates.Add(new HeroPanel.Plate { R = banner, Radius = Z(20), Fill = Theme.Window, Outside = true });
            plates.Add(new HeroPanel.Plate { R = banner, Radius = Z(20), ShadeLeft = 200, ShadeBottom = 150 });
            plates.Add(new HeroPanel.Plate { R = new RectangleF(0, 0, railW, H), Fill = Color.FromArgb(17, 17, 17) });

            int ix = banner.X + Z(32), iw = Math.Max(Z(220), banner.Width / 2);
            PlaceChip(g, stateChip, ix, banner.Y + Z(28));
            PlaceTitle(g, ix, stateChip.Bottom + Z(14), Clamp(bh * 34 / 100, Z(70), Z(124)), iw);
            Place(g, heroSub, ix, heroTitle.Bottom + Z(10), iw);
            Place(g, heroStatus, ix, heroSub.Bottom + Z(4), iw);
            int pr = banner.Right - Z(28), pb = banner.Bottom - Z(24);
            playButton.Bounds = new Rectangle(pr - Z(180), pb - Z(54), Z(180), Z(54));
            menuButton.Bounds = new Rectangle(playButton.Left - Z(10) - Z(54), playButton.Top, Z(54), Z(54));
            menuButton.Visible = true;
            consoleBox.Bounds = new Rectangle(menuButton.Left - Z(10) - Z(200), playButton.Top, Z(200), Z(54));
            int fw = Math.Max(Z(80), consoleBox.Left - ix - Z(24));
            var fs = heroFolder.Measure(g, fw);
            heroFolder.Bounds = new Rectangle(ix, pb - fs.Height - Z(2), Math.Min(fs.Width, fw), fs.Height);
            // the play time above Play, where the banner is shaded
            var vs = playtimeValue.Measure(g, Z(300));
            PlaceRight(g, playtimeValue, pr, playButton.Top - Z(14) - vs.Height, Z(300));
            var cs = playtimeCaption.Measure(g, Z(300));
            PlaceRight(g, playtimeCaption, pr, playtimeValue.Top - Z(4) - cs.Height, Z(300));

            // the shortcuts, as posters on the page
            Place(g, sectionLabel, lx + Z(2), banner.Bottom + Z(26), banner.Width);
            int py = sectionLabel.Bottom + Z(14), ph = Math.Min(Z(300), H - Z(28) - py);
            bool posters = ph >= Z(120);
            sectionLabel.Visible = posters;
            if (posters)
            {
                int pg = Z(18), n = tiles.Length;
                int tw = Math.Min((banner.Width - pg * (n - 1)) / n, (int)(ph * 0.95f));
                for (int i = 0; i < n; i++)
                {
                    tiles[i].Visible = true;
                    tiles[i].Bounds = new Rectangle(lx + i * (tw + pg), py, tw, ph);
                }
            }
            return cards;
        }
    }
}
