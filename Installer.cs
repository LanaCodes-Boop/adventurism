// Adventurism - one-file installer / uninstaller for the No Rest for the Wicked mod pack.
// Written for the C# 5 compiler that ships with Windows (.NET Framework 4.x), so no newer syntax.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Adventurism")]
[assembly: AssemblyProduct("Adventurism")]
[assembly: AssemblyDescription("Mod pack installer for No Rest for the Wicked")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Adventurism
{
    // ------------------------------------------------------------------------------------------
    // What gets written to and removed from the game folder.
    // ------------------------------------------------------------------------------------------
    static class Engine
    {
        public const string GameExe = "NoRestForTheWicked.exe";
        public const string MadeForBuild = "27544212";
        const string ManifestName = "Adventurism.manifest";   // list of what this program put in the folder
        const string BackupName = "Adventurism.backup";       // files that were there before and got replaced
        static readonly string[] TopDirs = { "MelonLoader", "Mods", "UserLibs", "UserData", "Plugins" };

        public static string Root;

        public static bool InGameFolder { get { return File.Exists(Path.Combine(Root, GameExe)); } }
        public static bool Installed { get { return File.Exists(Path.Combine(Root, ManifestName)); } }

        public static bool GameRunning
        {
            get { try { return Process.GetProcessesByName("NoRestForTheWicked").Length > 0; } catch { return false; } }
        }

        // The mod loader runs on Microsoft's .NET 6 runtime, which is not part of Windows.
        public static bool HasDotnet6
        {
            get
            {
                try
                {
                    string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet\shared\Microsoft.NETCore.App");
                    return Directory.Exists(d) && Directory.GetDirectories(d, "6.*").Length > 0;
                }
                catch { return true; }
            }
        }

        // Steam writes the installed build number two folders up (steamapps\appmanifest_<id>.acf).
        public static string GameBuild()
        {
            try
            {
                string p = Path.GetFullPath(Path.Combine(Root, @"..\..\appmanifest_1371980.acf"));
                if (!File.Exists(p)) return null;
                Match m = Regex.Match(File.ReadAllText(p), "\"buildid\"\\s+\"(\\d+)\"");
                return m.Success ? m.Groups[1].Value : null;
            }
            catch { return null; }
        }

        sealed class Manifest
        {
            public readonly HashSet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Backups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, bool> DirExisted = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public string Version = "";
            public int Loader;
        }

        // What the newest release on GitHub says about itself (its version.txt).
        public sealed class Remote
        {
            public string Version = "", Tag = "", LoaderTag = "", GameBuild = "", ModsSha = "", PayloadSha = "", Notes = "";
            public int Loader;
        }

        // Releases of the pack. "latest/download/<file>" is GitHub's fixed address for the newest release.
        public static string Feed = "https://github.com/" + BuildInfo.Repo + "/releases";

        static WebRequest Req(string url)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;      // TLS 1.2, which GitHub requires
            WebRequest r = WebRequest.Create(url);
            r.Timeout = 15000;
            HttpWebRequest h = r as HttpWebRequest;
            if (h != null) { h.UserAgent = "Adventurism"; h.AllowAutoRedirect = true; }
            return r;
        }

        public static Remote Check()
        {
            string text;
            using (WebResponse resp = Req(Feed + "/latest/download/version.txt").GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                text = sr.ReadToEnd();
            Remote r = new Remote();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim(); int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (k == "version") r.Version = v; else if (k == "tag") r.Tag = v; else if (k == "loader") int.TryParse(v, out r.Loader);
                else if (k == "loader_tag") r.LoaderTag = v; else if (k == "game_build") r.GameBuild = v;
                else if (k == "mods_sha256") r.ModsSha = v; else if (k == "payload_sha256") r.PayloadSha = v; else if (k == "notes") r.Notes = v;
            }
            new Version(r.Version);      // throws when the file is not what we expect
            return r;
        }

        public static string InstalledVersion()
        {
            Manifest m = ReadManifest();
            if (m == null) return "";
            return m.Version.Length > 0 ? m.Version : "1.0.0";
        }

        public static bool IsNewer(Remote r)
        {
            try { return new Version(r.Version) > new Version(InstalledVersion()); } catch { return false; }
        }

        // Mod-only update: a small download. When the loader changed too: the whole pack of the release
        // that last changed the loader, then the newest mods on top (that pack can hold older mods).
        public static void Update(Remote r, Action<float, string> report)
        {
            Manifest m = ReadManifest();
            if (m == null) throw new InvalidOperationException("Adventurism is not installed in this folder.");
            bool full = r.Loader != m.Loader;
            if (full && GameRunning) throw new InvalidOperationException("This update also renews the mod loader, which the running game is using. Close the game, then press Update again.");
            bool modsToo = !full || r.Tag != r.LoaderTag;
            string pack = null, mods = null;
            try
            {
                // download and check everything first, so a bad download changes nothing
                if (full) pack = Fetch(Feed + "/download/" + r.LoaderTag + "/payload.zip", r.PayloadSha, report, 0f, 0.55f);
                if (modsToo) mods = Fetch(Feed + "/download/" + r.Tag + "/mods.zip", r.ModsSha, report, full ? 0.55f : 0f, 0.6f);
                if (full) using (FileStream fs = File.OpenRead(pack)) Apply(fs, true, r.Version, r.Loader, report, 0.6f, modsToo ? 0.95f : 1f);
                if (modsToo) using (FileStream fs = File.OpenRead(mods)) Apply(fs, false, r.Version, r.Loader, report, full ? 0.95f : 0.6f, 1f);
            }
            finally
            {
                try { if (pack != null) File.Delete(pack); } catch { }
                try { if (mods != null) File.Delete(mods); } catch { }
            }
        }

        // Downloads one file of a release to a temporary file and compares it with its published SHA-256.
        static string Fetch(string url, string want, Action<float, string> report, float p0, float p1)
        {
            if (want.Length != 64) throw new InvalidOperationException("The update has no check value. Try again later.");
            string tmp = Path.Combine(Path.GetTempPath(), "Adventurism_" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (WebResponse resp = Req(url).GetResponse())
                using (Stream src = resp.GetResponseStream())
                using (FileStream dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    long total = resp.ContentLength, done = 0; byte[] buf = new byte[1 << 16]; int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n); done += n;
                        report(p0 + (p1 - p0) * (total > 0 ? (float)done / total : Math.Min(0.9f, done / 150000000f)), "Downloading");
                    }
                }
                string got;
                using (SHA256 sha = SHA256.Create())
                using (FileStream fs = File.OpenRead(tmp))
                    got = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (!string.Equals(got, want, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The download does not match what was published. Nothing was changed. Try again.");
                return tmp;
            }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }

        static bool IsModPath(string rel)
        {
            return rel.StartsWith("Mods\\", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("UserLibs\\", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rel, "Adventurism_README.txt", StringComparison.OrdinalIgnoreCase);
        }

        static Manifest ReadManifest()
        {
            string p = Path.Combine(Root, ManifestName);
            if (!File.Exists(p)) return null;
            Manifest m = new Manifest();
            foreach (string line in File.ReadAllLines(p))
            {
                string[] a = line.Split('\t');
                if (a.Length >= 2 && a[0] == "F") m.Files.Add(a[1]);
                else if (a.Length >= 2 && a[0] == "B") m.Backups.Add(a[1]);
                else if (a.Length >= 3 && a[0] == "D") m.DirExisted[a[1]] = a[2] == "1";
                else if (a.Length >= 2 && a[0] == "V") m.Version = a[1];
                else if (a.Length >= 2 && a[0] == "L") int.TryParse(a[1], out m.Loader);
            }
            return m;
        }

        static void WriteManifest(Manifest m)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("V\t").Append(m.Version).Append("\r\n").Append("L\t").Append(m.Loader).Append("\r\n");
            foreach (KeyValuePair<string, bool> d in m.DirExisted) sb.Append("D\t").Append(d.Key).Append('\t').Append(d.Value ? "1" : "0").Append("\r\n");
            foreach (string b in m.Backups) sb.Append("B\t").Append(b).Append("\r\n");
            foreach (string f in m.Files) sb.Append("F\t").Append(f).Append("\r\n");
            File.WriteAllText(Path.Combine(Root, ManifestName), sb.ToString());
        }

        // A path from the archive or the manifest, checked to stay inside the game folder.
        static string Inside(string rel)
        {
            string root = Path.GetFullPath(Root).TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected path: " + rel);
            return full;
        }

        public static void Install(Action<float, string> report)
        {
            using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            {
                if (res == null) throw new InvalidOperationException("This copy of Adventurism has no files inside it.");
                Apply(res, true, BuildInfo.Version, BuildInfo.Loader, report, 0f, 1f);
            }
        }

        // Puts the files of one archive in the game folder. "full" = the whole pack (loader and mods);
        // otherwise a mod-only update, which may only touch Mods, UserLibs and the readme.
        static void Apply(Stream zipStream, bool full, string version, int loader, Action<float, string> report, float p0, float p1)
        {
            Manifest prev = ReadManifest();
            Manifest m = prev ?? new Manifest();
            if (prev == null)
                foreach (string d in TopDirs) m.DirExisted[d] = Directory.Exists(Path.Combine(Root, d));
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (ZipArchive zip = new ZipArchive(zipStream, ZipArchiveMode.Read, true))
                {
                    long total = 0, done = 0;
                    foreach (ZipArchiveEntry e in zip.Entries) total += e.Length;
                    if (total == 0) total = 1;
                    byte[] buf = new byte[1 << 16];
                    // First look only: which files differ, and can each of those be written? A running game
                    // locks the mod files it has loaded. If one of those must change, nothing is touched.
                    HashSet<string> same = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        if (e.FullName.EndsWith("/") || e.Name.Length == 0) continue;
                        string rel = e.FullName.Replace('/', '\\');
                        if (!full && !IsModPath(rel)) throw new InvalidOperationException("Unexpected file in the update: " + rel);
                        string dest = Inside(rel);
                        if (!File.Exists(dest) || rel.StartsWith("UserData\\", StringComparison.OrdinalIgnoreCase)) continue;
                        byte[] have;
                        try { have = File.ReadAllBytes(dest); } catch { have = null; }
                        if (have != null && have.LongLength == e.Length)
                        {
                            byte[] want = new byte[have.Length];
                            using (Stream src = e.Open()) { int at = 0, n; while (at < want.Length && (n = src.Read(want, at, want.Length - at)) > 0) at += n; }
                            bool eq = true;
                            for (int i = 0; i < have.Length; i++) if (have[i] != want[i]) { eq = false; break; }
                            if (eq) { same.Add(rel); continue; }
                        }
                        try { using (FileStream t = new FileStream(dest, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                        catch
                        {
                            throw new InvalidOperationException(GameRunning
                                ? "This update changes " + e.Name + ", which the running game is using. Nothing was changed. Close the game, then press Update again."
                                : "Cannot write " + rel + ". Nothing was changed. Close anything that uses it and try again.");
                        }
                    }
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        if (e.FullName.EndsWith("/") || e.Name.Length == 0) continue;
                        string rel = e.FullName.Replace('/', '\\');
                        if (!full && !IsModPath(rel)) throw new InvalidOperationException("Unexpected file in the update: " + rel);
                        string dest = Inside(rel);
                        seen.Add(rel);
                        if (same.Contains(rel)) { done += e.Length; m.Files.Add(rel); report(p0 + (p1 - p0) * done / total, e.Name); continue; }
                        bool ours = m.Files.Contains(rel);
                        // settings files: never replace the ones somebody already has
                        if (rel.StartsWith("UserData\\", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) { done += e.Length; continue; }
                        if (File.Exists(dest) && !ours)
                        {
                            string keep = Inside(Path.Combine(BackupName, rel));
                            Directory.CreateDirectory(Path.GetDirectoryName(keep));
                            if (File.Exists(keep)) File.Delete(keep);
                            File.Move(dest, keep);
                            m.Backups.Add(rel);
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        using (Stream src = e.Open())
                        using (FileStream dst = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        {
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                dst.Write(buf, 0, n);
                                done += n;
                                report(p0 + (p1 - p0) * done / total, e.Name);
                            }
                        }
                        m.Files.Add(rel);
                    }
                }
                // files an older version of the pack put here that the new one no longer has
                List<string> gone = new List<string>();
                foreach (string rel in m.Files)
                    if (!seen.Contains(rel) && !rel.StartsWith("UserData\\", StringComparison.OrdinalIgnoreCase) && (full || IsModPath(rel))) gone.Add(rel);
                foreach (string rel in gone)
                {
                    string p = Inside(rel);
                    try { if (File.Exists(p)) File.Delete(p); } catch { if (GameRunning) continue; throw; }
                    m.Files.Remove(rel);
                }
                m.Version = version; m.Loader = loader;
            }
            finally { WriteManifest(m); }     // also after a failure, so "Uninstall" can clean up
            report(p1, "");
        }

        public static void Uninstall(Action<float, string> report)
        {
            Manifest m = ReadManifest();
            if (m == null) throw new InvalidOperationException("Adventurism is not installed in this folder.");
            int i = 0, count = Math.Max(1, m.Files.Count);
            foreach (string rel in m.Files)
            {
                string p = Inside(rel);
                if (File.Exists(p)) { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); }
                report(0.85f * (++i) / count, Path.GetFileName(rel));
            }
            foreach (string d in TopDirs)
            {
                bool existed; if (!m.DirExisted.TryGetValue(d, out existed)) existed = true;
                string p = Inside(d);
                if (!Directory.Exists(p)) continue;
                // The loader's own folder also holds what it wrote while running (logs, caches): all of it goes
                // when this program created the folder. Every other folder only goes when nothing is left in it.
                if (d == "MelonLoader" && !existed) Directory.Delete(p, true);
                else PruneEmpty(p, !existed);
            }
            foreach (string rel in m.Backups)
            {
                string keep = Inside(Path.Combine(BackupName, rel)), dest = Inside(rel);
                if (!File.Exists(keep)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(keep, dest);
            }
            string backup = Inside(BackupName);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            File.Delete(Path.Combine(Root, ManifestName));
            report(1f, "");
        }

        static void PruneEmpty(string dir, bool removeSelf)
        {
            foreach (string sub in Directory.GetDirectories(dir)) PruneEmpty(sub, true);
            if (removeSelf && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
        }
    }

    // ------------------------------------------------------------------------------------------
    // The window: everything is drawn by hand, 60 times a second.
    // ------------------------------------------------------------------------------------------
    sealed class Stage : Form
    {
        enum Mode { NotFound, Ready, Installed, Working, Done, Failed }

        sealed class Dot { public float X, Y, Vx, Vy, Life, Max, Size, Warm, Phase; }
        sealed class Btn { public RectangleF R; public string Text; public bool Primary; public Action Act; public float Hover; }

        const int W = 820, H = 480;
        const float RingX = 655f, RingY = 222f;
        static readonly Color Gold = Color.FromArgb(232, 190, 110);
        static readonly Color Ink = Color.FromArgb(222, 212, 196);
        static readonly Color Muted = Color.FromArgb(142, 132, 118);
        static readonly Color Warn = Color.FromArgb(240, 170, 80);

        readonly Random _rnd = new Random();
        readonly List<Dot> _embers = new List<Dot>();
        readonly List<Dot> _sparks = new List<Dot>();
        readonly List<Btn> _buttons = new List<Btn>();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        readonly Stopwatch _clock = new Stopwatch();
        readonly bool _live;

        Mode _mode;
        float _t, _last, _ringAngle, _ringSpeed = 1f, _shown, _flash, _workStart;
        string _status = "", _detail = "", _warning = "", _workTitle = "";
        Point _mouse = new Point(-1, -1);
        RectangleF _closeBox = new RectangleF(W - 46, 12, 32, 32);

        // set by the worker thread, read by the window
        volatile float _progress;
        volatile string _file = "";
        volatile bool _workDone;
        bool _liveUpd;              // this update was applied while the game was running
        volatile string _workError;
        string _ver = "";
        int _job;                               // 0 install, 1 uninstall, 2 update
        Engine.Remote _offer;                   // newer release, shown with an Update button
        volatile Engine.Remote _found;          // set by the background check
        bool _checking;

        // title lettering, measured once
        FontFamily _serif;
        float[] _letterX;
        const string Title = "ADVENTURISM";
        const float TitleX = 54f, TitleY = 112f, TitleSize = 47f, TitleGap = 5f;

        public Stage(bool live)
        {
            _live = live;
            Text = "Adventurism";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(W, H);
            BackColor = Color.FromArgb(11, 10, 9);
            DoubleBuffered = true;
            try { _serif = new FontFamily("Palatino Linotype"); } catch { _serif = FontFamily.GenericSerif; }
            try { _art = LoadArt(); } catch { _art = null; }
            try { Icon = MakeIcon(); } catch { }
            for (int i = 0; i < 70; i++) { Dot d = NewEmber(); d.Y = (float)_rnd.NextDouble() * H; d.Life = (float)_rnd.NextDouble() * d.Max; _embers.Add(d); }
            Look();
            if (live)
            {
                Opacity = 0;
                _clock.Start();
                _timer.Interval = 15;
                _timer.Tick += delegate { float now = (float)_clock.Elapsed.TotalSeconds; Step(Math.Min(0.05f, now - _last)); _last = now; Invalidate(); };
                _timer.Start();
            }
        }

        // ---- what to show ---------------------------------------------------------------------
        void Look()
        {
            _warning = "";
            if (!Engine.InGameFolder)
            {
                SetMode(Mode.NotFound, "Game not found here.",
                    "Put Adventurism.exe in the No Rest for the Wicked folder, next to " + Engine.GameExe + ", and run it from there.");
                return;
            }
            string build = Engine.GameBuild();
            if (!Engine.HasDotnet6) _warning = "Microsoft .NET 6 runtime (x64) is missing. The mod loader cannot start without it.";
            else if (build != null && build != Engine.MadeForBuild)
                _warning = "Made for game build " + Engine.MadeForBuild + " (experimental branch). Yours is " + build + ", so the mods may not load.";
            if (Engine.Installed) { ShowInstalled(); CheckOnline(); }
            else SetMode(Mode.Ready, "Ready to install.", "Third-person camera, minimap and the F6 menu. For solo play.");
        }

        void ShowInstalled()
        {
            if (_offer != null)
            {
                string notes = _offer.Notes.Length > 0 ? _offer.Notes : "A newer version of the mods is ready.";
                string build = Engine.GameBuild();
                if (_offer.GameBuild.Length > 0 && build != null && build != _offer.GameBuild) notes += "  (Made for game build " + _offer.GameBuild + ".)";
                SetMode(Mode.Installed, "Update " + _offer.Version + " is available.", notes);
            }
            else SetMode(Mode.Installed, "Adventurism " + Engine.InstalledVersion() + " is installed.", "Start the game and press F6 for the menu.");
        }

        // Asks GitHub for the newest version, without holding up the window. No internet = no offer.
        void CheckOnline()
        {
            if (_checking) return;
            _checking = true;
            Thread th = new Thread(delegate ()
            {
                try { Engine.Remote r = Engine.Check(); if (Engine.IsNewer(r)) _found = r; } catch { }
                _checking = false;
            });
            th.IsBackground = true;
            th.Start();
        }

        void SetMode(Mode mode, string status, string detail)
        {
            _mode = mode; _status = status; _detail = detail;
            try { _ver = "v" + (Engine.Installed ? Engine.InstalledVersion() : BuildInfo.Version); } catch { }
            _buttons.Clear();
            switch (mode)
            {
                case Mode.Ready: AddButton("Install", true, delegate { Begin(0); }); break;
                case Mode.Installed:
                    if (_offer != null) { AddButton("Update", true, delegate { Begin(2); }); AddButton("Uninstall", false, delegate { Begin(1); }); }
                    else { AddButton("Uninstall", true, delegate { Begin(1); }); AddButton("Reinstall", false, delegate { Begin(0); }); }
                    break;
                case Mode.Working: break;
                default: AddButton("Close", true, delegate { Close(); }); break;
            }
            if ((mode == Mode.Ready || mode == Mode.Installed) && !Engine.HasDotnet6)
                AddButton("Get .NET 6", false, delegate { try { Process.Start("https://dotnet.microsoft.com/download/dotnet/6.0"); } catch { } });
        }

        void AddButton(string text, bool primary, Action act)
        {
            float x = 56f;
            foreach (Btn b in _buttons) x = b.R.Right + 14f;
            Btn n = new Btn(); n.R = new RectangleF(x, 378f, primary ? 172f : 150f, 44f); n.Text = text; n.Primary = primary; n.Act = act;
            _buttons.Add(n);
        }

        void Begin(int job)
        {
            _liveUpd = job == 2 && Engine.GameRunning;
            if (Engine.GameRunning && job != 2) { _status = "Close the game first."; _detail = "No Rest for the Wicked is running. Close it, then press the button again."; return; }
            _job = job;
            Engine.Remote offer = _offer;
            _workTitle = job == 0 ? "Installing Adventurism" : (job == 1 ? "Removing Adventurism" : "Updating Adventurism");
            _progress = 0f; _shown = 0f; _file = ""; _workDone = false; _workError = null; _workStart = _t;
            SetMode(Mode.Working, _workTitle, "");
            Thread th = new Thread(delegate ()
            {
                try { if (job == 0) Engine.Install(Report); else if (job == 1) Engine.Uninstall(Report); else Engine.Update(offer, Report); }
                catch (Exception e) { _workError = e.Message; }
                _workDone = true;
            });
            th.IsBackground = true;
            th.Start();
        }

        void Report(float p, string file) { _progress = p; _file = file; }

        // ---- animation ------------------------------------------------------------------------
        Dot NewEmber()
        {
            Dot d = new Dot();
            d.X = (float)_rnd.NextDouble() * W; d.Y = H + 6f;
            d.Vx = ((float)_rnd.NextDouble() - 0.5f) * 14f; d.Vy = -(14f + (float)_rnd.NextDouble() * 34f);
            d.Max = 5f + (float)_rnd.NextDouble() * 7f; d.Size = 0.8f + (float)_rnd.NextDouble() * 1.9f;
            d.Warm = (float)_rnd.NextDouble(); d.Phase = (float)_rnd.NextDouble() * 6.28f;
            return d;
        }

        void Burst()
        {
            for (int i = 0; i < 150; i++)
            {
                double a = _rnd.NextDouble() * Math.PI * 2; float sp = 60f + (float)_rnd.NextDouble() * 260f;
                Dot d = new Dot(); d.X = RingX; d.Y = RingY; d.Vx = (float)Math.Cos(a) * sp; d.Vy = (float)Math.Sin(a) * sp;
                d.Max = 0.7f + (float)_rnd.NextDouble() * 1.1f; d.Size = 1f + (float)_rnd.NextDouble() * 2.2f; d.Warm = (float)_rnd.NextDouble();
                _sparks.Add(d);
            }
            _flash = 1f;
        }

        public void Step(float dt)
        {
            _t += dt;
            if (_live && _t < 0.45f) Opacity = Math.Min(1.0, _t / 0.4); else if (_live && Opacity < 1) Opacity = 1;

            bool working = _mode == Mode.Working;
            _ringSpeed += ((working ? 4.2f : 1f) - _ringSpeed) * Math.Min(1f, dt * 2.5f);
            _ringAngle += dt * _ringSpeed * 22f;
            _flash = Math.Max(0f, _flash - dt * 0.9f);

            // embers: more of them, and faster, while working
            int want = working ? 150 : 80;
            if (_embers.Count < want && _rnd.NextDouble() < (working ? 0.9 : 0.35)) _embers.Add(NewEmber());
            for (int i = _embers.Count - 1; i >= 0; i--)
            {
                Dot d = _embers[i];
                d.Life += dt;
                float boost = working ? 1.8f : 1f;
                d.X += (d.Vx + (float)Math.Sin(_t * 0.9f + d.Phase) * 10f) * dt;
                d.Y += d.Vy * boost * dt;
                if (d.Life > d.Max || d.Y < -10f) _embers.RemoveAt(i);
            }
            for (int i = _sparks.Count - 1; i >= 0; i--)
            {
                Dot d = _sparks[i];
                d.Life += dt; d.X += d.Vx * dt; d.Y += d.Vy * dt; d.Vy += 170f * dt; d.Vx *= 1f - dt * 1.4f; d.Vy *= 1f - dt * 0.6f;
                if (d.Life > d.Max) _sparks.RemoveAt(i);
            }
            foreach (Btn b in _buttons)
                b.Hover += ((b.R.Contains(_mouse) ? 1f : 0f) - b.Hover) * Math.Min(1f, dt * 12f);

            // the background check found a newer release: offer it (also right after a fresh install)
            if (_found != null && (_mode == Mode.Installed || (_mode == Mode.Done && _job == 0)))
            {
                _offer = _found; _found = null;
                ShowInstalled();
            }

            if (working)
            {
                // the bar never jumps: it chases the real progress, and the finish waits for it
                float target = _progress;
                _shown += (target - _shown) * Math.Min(1f, dt * 4f);
                if (target >= 1f && _shown > 0.985f) _shown = 1f;
                string f = _file;
                _detail = string.IsNullOrEmpty(f) ? "" : f;
                if (_workDone && (_workError != null || (_shown >= 1f && _t - _workStart > 2.4f)))
                {
                    if (_workError != null) SetMode(Mode.Failed, "That did not work.", _workError);
                    else
                    {
                        Burst();
                        Engine.Remote was = _offer; _offer = null; _found = null;
                        if (_job == 0) { SetMode(Mode.Done, "Installed. Have fun out there.", "Start the game and press F6 for the menu. F9 switches between controller and mouse + keyboard."); CheckOnline(); }
                        else if (_job == 2) SetMode(Mode.Done, "Updated to " + (was != null ? was.Version : "the newest version") + ".", _liveUpd ? "Your running game picks the new mods up by itself within a few seconds. No restart needed." : "Start the game and press F6 for the menu.");
                        else SetMode(Mode.Done, "Removed.", "The game folder is back to how it was. Run Adventurism again any time to put the mods back.");
                    }
                }
            }
        }

        // ---- drawing --------------------------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics); }

        static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        static float EaseOut(float v) { v = 1f - Clamp01(v); return 1f - v * v * v; }
        static Color A(int alpha, Color c) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c); }

        static void Glow(Graphics g, float x, float y, float r, Color c, int alpha)
        {
            if (alpha <= 0 || r <= 0.5f) return;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(x - r, y - r, r * 2, r * 2);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = A(alpha, c); b.SurroundColors = new Color[] { A(0, c) };
                    g.FillPath(b, p);
                }
            }
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        public void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using (LinearGradientBrush bg = new LinearGradientBrush(new Point(0, 0), new Point(0, H), Color.FromArgb(9, 9, 10), Color.FromArgb(24, 17, 12)))
                g.FillRectangle(bg, 0, 0, W, H);
            if (_art != null) g.DrawImageUnscaled(_art, 0, 0);
            // slow drifting light: cold from the left, warm behind the compass
            Glow(g, 150f + (float)Math.Sin(_t * 0.23f) * 70f, 400f + (float)Math.Cos(_t * 0.19f) * 30f, 330f, Color.FromArgb(40, 70, 86), 46);
            Glow(g, RingX + (float)Math.Sin(_t * 0.31f) * 18f, RingY + 10f, 300f, Color.FromArgb(200, 110, 40), 34 + (int)(_flash * 60));

            DrawRing(g);
            DrawDots(g);
            DrawTitle(g);
            DrawText(g);
            DrawButtons(g);

            using (Pen edge = new Pen(A(70, Gold), 1f)) g.DrawRectangle(edge, 0.5f, 0.5f, W - 1, H - 1);
            if (_mode != Mode.Working)
            {
                bool hot = _closeBox.Contains(_mouse);
                using (Pen x = new Pen(A(hot ? 255 : 130, hot ? Gold : Ink), 1.6f))
                {
                    float cx = _closeBox.X + 16, cy = _closeBox.Y + 16;
                    g.DrawLine(x, cx - 6, cy - 6, cx + 6, cy + 6); g.DrawLine(x, cx + 6, cy - 6, cx - 6, cy + 6);
                }
            }
        }

        void DrawRing(Graphics g)
        {
            bool working = _mode == Mode.Working;
            float pulse = 0.5f + 0.5f * (float)Math.Sin(_t * 1.7f);

            // tick marks, turning slowly
            for (int i = 0; i < 60; i++)
            {
                double a = (_ringAngle * 0.3 + i * 6) * Math.PI / 180.0;
                bool major = i % 5 == 0;
                float r1 = 120f, r2 = major ? 131f : 125f;
                using (Pen p = new Pen(A(major ? 120 : 48, Gold), major ? 1.4f : 1f))
                    g.DrawLine(p, RingX + (float)Math.Cos(a) * r1, RingY + (float)Math.Sin(a) * r1, RingX + (float)Math.Cos(a) * r2, RingY + (float)Math.Sin(a) * r2);
            }
            RectangleF outer = new RectangleF(RingX - 110, RingY - 110, 220, 220);
            using (Pen p = new Pen(A(46, Gold), 1f)) g.DrawEllipse(p, outer);

            // the outer ring fills up with the installation
            float fill = working ? _shown : (_mode == Mode.Done ? 1f : 0f);
            if (fill > 0.002f)
            {
                using (Pen p = new Pen(A(235, Gold), 3f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawArc(p, outer, -90f, 360f * fill); }
                if (working)
                {
                    double a = (-90 + 360 * fill) * Math.PI / 180.0;
                    float hx = RingX + (float)Math.Cos(a) * 110f, hy = RingY + (float)Math.Sin(a) * 110f;
                    Glow(g, hx, hy, 26f, Color.FromArgb(255, 200, 120), 170);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 244, 220))) g.FillEllipse(b, hx - 3.5f, hy - 3.5f, 7, 7);
                }
            }

            RectangleF mid = new RectangleF(RingX - 86, RingY - 86, 172, 172);
            using (Pen p = new Pen(A(130, Gold), 2f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                for (int k = 0; k < 3; k++) g.DrawArc(p, mid, _ringAngle + k * 120f, 72f);
            }
            RectangleF inner = new RectangleF(RingX - 62, RingY - 62, 124, 124);
            using (Pen p = new Pen(A(84, Gold), 1.5f))
                for (int k = 0; k < 2; k++) g.DrawArc(p, inner, -_ringAngle * 1.6f + k * 180f, 112f);

            // compass star in the middle
            Glow(g, RingX, RingY, 66f, Color.FromArgb(255, 180, 90), 34 + (int)(pulse * 26) + (int)(_flash * 150));
            float turn = (float)Math.Sin(_t * 0.6f) * 8f + (working ? _ringAngle * 0.5f : 0f);
            Star(g, 20f, 6f, turn + 45f, 120);
            Star(g, 36f + pulse * 2f, 9f, turn, 235);
        }

        void Star(Graphics g, float longR, float shortR, float degrees, int alpha)
        {
            PointF[] pts = new PointF[8];
            for (int i = 0; i < 8; i++)
            {
                double a = (degrees - 90 + i * 45) * Math.PI / 180.0; float r = i % 2 == 0 ? longR : shortR;
                pts[i] = new PointF(RingX + (float)Math.Cos(a) * r, RingY + (float)Math.Sin(a) * r);
            }
            using (LinearGradientBrush b = new LinearGradientBrush(new PointF(RingX, RingY - longR - 1), new PointF(RingX, RingY + longR + 1),
                       A(alpha, Color.FromArgb(255, 232, 180)), A(alpha, Color.FromArgb(196, 138, 56))))
                g.FillPolygon(b, pts);
        }

        void DrawDots(Graphics g)
        {
            foreach (Dot d in _embers)
            {
                float k = d.Life / d.Max; float fade = Clamp01(k * 5f) * Clamp01((1f - k) * 2f);
                float tw = 0.75f + 0.25f * (float)Math.Sin(_t * 5f + d.Phase * 3f);
                Color c = Color.FromArgb(255, 140 + (int)(d.Warm * 75), 50 + (int)(d.Warm * 80));
                int a = (int)(fade * tw * 210);
                using (SolidBrush halo = new SolidBrush(A(a / 14, c))) g.FillEllipse(halo, d.X - d.Size * 2.2f, d.Y - d.Size * 2.2f, d.Size * 4.4f, d.Size * 4.4f);
                using (SolidBrush core = new SolidBrush(A(a, c))) g.FillEllipse(core, d.X - d.Size * 0.5f, d.Y - d.Size * 0.5f, d.Size, d.Size);
            }
            foreach (Dot d in _sparks)
            {
                float fade = 1f - d.Life / d.Max;
                Color c = Color.FromArgb(255, 190 + (int)(d.Warm * 50), 110 + (int)(d.Warm * 90));
                using (Pen p = new Pen(A((int)(fade * 255), c), d.Size * 0.8f))
                { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawLine(p, d.X, d.Y, d.X - d.Vx * 0.035f, d.Y - d.Vy * 0.035f); }
            }
        }

        void DrawTitle(Graphics g)
        {
            StringFormat tf = StringFormat.GenericTypographic;
            if (_letterX == null)
            {
                _letterX = new float[Title.Length + 1];
                using (Font f = new Font(_serif, TitleSize, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float x = TitleX;
                    for (int i = 0; i < Title.Length; i++) { _letterX[i] = x; x += g.MeasureString(Title.Substring(i, 1), f, 1000, tf).Width + TitleGap; }
                    _letterX[Title.Length] = x - TitleGap;
                }
            }
            float end = _letterX[Title.Length];

            // small line above the title
            using (Font f = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(A((int)(EaseOut((_t - 0.1f) / 0.6f) * 200), Muted)))
                Spaced(g, "NO REST FOR THE WICKED  /  MOD PACK", f, b, TitleX + 2f, 86f, 2.6f);

            // letters come in one after another
            using (GraphicsPath all = new GraphicsPath())
            {
                for (int i = 0; i < Title.Length; i++)
                {
                    float k = EaseOut((_t - 0.25f - i * 0.07f) / 0.55f);
                    if (k <= 0f) continue;
                    float y = TitleY + (1f - k) * 16f;
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddString(Title.Substring(i, 1), _serif, (int)FontStyle.Bold, TitleSize, new PointF(_letterX[i], y), tf);
                        using (LinearGradientBrush b = new LinearGradientBrush(new PointF(0, y + 4), new PointF(0, y + TitleSize + 8),
                                   A((int)(k * 255), Color.FromArgb(250, 230, 184)), A((int)(k * 255), Color.FromArgb(188, 136, 58))))
                            g.FillPath(b, p);
                        if (k > 0.98f) all.AddPath(p, false);
                    }
                }
                // a band of light crosses the finished title now and then (all the time while working)
                float period = _mode == Mode.Working ? 1.6f : 4.6f;
                float s = ((_t - 1.6f) % period) / 1.15f;
                if (_t > 1.6f && s >= 0f && s <= 1f && all.PointCount > 0)
                {
                    float bx = TitleX - 90f + (end - TitleX + 180f) * s;
                    GraphicsState st = g.Save();
                    g.SetClip(all);
                    using (LinearGradientBrush b = new LinearGradientBrush(new PointF(bx - 62, 0), new PointF(bx + 62, 0), Color.Transparent, Color.Transparent))
                    {
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(215, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) };
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        b.InterpolationColors = cb;
                        g.FillRectangle(b, bx - 60, TitleY - 6, 120, TitleSize + 30);
                    }
                    g.Restore(st);
                }
            }

            // rule under the title draws itself
            float line = EaseOut((_t - 0.9f) / 0.8f) * (end - TitleX);
            if (line > 1f)
                using (LinearGradientBrush b = new LinearGradientBrush(new PointF(TitleX - 1, 0), new PointF(TitleX + line + 1, 0), A(230, Gold), A(0, Gold)))
                    g.FillRectangle(b, TitleX, TitleY + TitleSize + 20f, line, 1.5f);
        }

        static void Spaced(Graphics g, string text, Font f, Brush b, float x, float y, float gap)
        {
            StringFormat tf = StringFormat.GenericTypographic;
            foreach (char c in text)
            {
                if (c == ' ') { x += f.Size * 0.32f + gap; continue; }
                string s = c.ToString();
                g.DrawString(s, f, b, x, y, tf);
                x += g.MeasureString(s, f, 1000, tf).Width + gap;
            }
        }

        void DrawText(Graphics g)
        {
            float appear = EaseOut((_t - 1.2f) / 0.6f);
            if (appear <= 0f) return;
            bool working = _mode == Mode.Working;
            string status = _status;
            if (working) status += new string('.', 1 + (int)(_t * 2.5f) % 3);

            using (Font f = new Font("Segoe UI Semibold", 19f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(A((int)(appear * 255), _mode == Mode.Failed ? Warn : Ink)))
                g.DrawString(status, f, b, 53f, 216f);

            using (Font f = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                float y = 250f;
                using (SolidBrush b = new SolidBrush(A((int)(appear * 255), Muted)))
                {
                    string detail = working && _detail.Length > 0 ? _detail + "   " + ((int)(_shown * 100)).ToString() + "%" : _detail;
                    RectangleF box = new RectangleF(55f, y, 440f, 60f);
                    g.DrawString(detail, f, b, box);
                    y += Math.Max(20f, g.MeasureString(detail, f, 440).Height) + 6f;
                }
                if (_warning.Length > 0 && !working && (_mode == Mode.Ready || _mode == Mode.Installed))
                    using (SolidBrush b = new SolidBrush(A((int)(appear * 255), Warn)))
                        g.DrawString(_warning, f, b, new RectangleF(55f, y, 440f, 60f));
            }

            if (working)
            {
                // progress line with a bright head
                float x0 = 56f, x1 = 476f, y = 346f, hx = x0 + (x1 - x0) * _shown;
                using (SolidBrush b = new SolidBrush(A(40, Gold))) g.FillRectangle(b, x0, y, x1 - x0, 3f);
                if (hx - x0 > 0.5f)
                    using (LinearGradientBrush b = new LinearGradientBrush(new PointF(x0 - 1, 0), new PointF(hx + 1, 0), Color.FromArgb(176, 120, 48), Color.FromArgb(255, 226, 160)))
                        g.FillRectangle(b, x0, y, hx - x0, 3f);
                Glow(g, hx, y + 1.5f, 22f, Color.FromArgb(255, 200, 120), 150);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 244, 220))) g.FillEllipse(b, hx - 3f, y - 1.5f, 6f, 6f);
            }

            using (Font f = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(A((int)(appear * 150), Muted)))
            {
                g.DrawString("Solo play only.  Run this file again to update or uninstall.", f, b, 55f, 444f);
                string v = _ver;
                g.DrawString(v, f, b, W - 22f - g.MeasureString(v, f).Width, 444f);
            }
        }

        void DrawButtons(Graphics g)
        {
            float appear = EaseOut((_t - 1.4f) / 0.5f);
            if (appear <= 0f) return;
            foreach (Btn bt in _buttons)
            {
                RectangleF r = bt.R; r.Offset(0f, (1f - appear) * 10f);
                using (GraphicsPath p = Rounded(r, 4f))
                {
                    if (bt.Primary)
                    {
                        Glow(g, r.X + r.Width / 2, r.Y + r.Height / 2, r.Width * 0.75f, Color.FromArgb(255, 180, 90), (int)(appear * (26 + bt.Hover * 60)));
                        using (LinearGradientBrush b = new LinearGradientBrush(new PointF(0, r.Y - 1), new PointF(0, r.Bottom + 1),
                                   A((int)(appear * 255), Color.FromArgb(246, 214 + (int)(bt.Hover * 20), 142 + (int)(bt.Hover * 40))),
                                   A((int)(appear * 255), Color.FromArgb(192 + (int)(bt.Hover * 22), 140 + (int)(bt.Hover * 22), 58))))
                            g.FillPath(b, p);
                    }
                    else
                    {
                        using (SolidBrush b = new SolidBrush(A((int)(appear * bt.Hover * 44), Gold))) g.FillPath(b, p);
                        using (Pen pen = new Pen(A((int)(appear * (120 + bt.Hover * 110)), Gold), 1.2f)) g.DrawPath(pen, p);
                    }
                }
                using (Font f = new Font("Segoe UI Semibold", 15f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush b = new SolidBrush(A((int)(appear * 255), bt.Primary ? Color.FromArgb(26, 18, 8) : Gold)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(bt.Text, f, b, r, sf);
                }
            }
        }

        Bitmap _art;

        // The group painting, fitted to the window and darkened once (left side most, for the text),
        // so drawing it every frame is one plain copy.
        static Bitmap LoadArt()
        {
            using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("art.jpg"))
            {
                if (res == null) return null;
                using (Image src = Image.FromStream(res))
                {
                    Bitmap bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        float k = (float)W / src.Width, dh = src.Height * k;
                        g.DrawImage(src, new RectangleF(0f, -dh * 0.045f, W, dh));
                        using (LinearGradientBrush b = new LinearGradientBrush(new Point(-1, 0), new Point(W + 1, 0), Color.FromArgb(232, 8, 7, 6), Color.FromArgb(120, 8, 7, 6)))
                            g.FillRectangle(b, 0, 0, W, H);
                        using (LinearGradientBrush b = new LinearGradientBrush(new Point(0, H - 171), new Point(0, H + 1), Color.FromArgb(0, 8, 7, 6), Color.FromArgb(215, 8, 7, 6)))
                            g.FillRectangle(b, 0, H - 170, W, 170);
                    }
                    return bmp;
                }
            }
        }

        Icon MakeIcon()
        {
            using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("art.jpg"))
                if (res != null)
                    using (Image src = Image.FromStream(res))
                    using (Bitmap pic = new Bitmap(32, 32))
                    {
                        using (Graphics g = Graphics.FromImage(pic))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            int sq = Math.Min(src.Width, src.Height);
                            g.DrawImage(src, new Rectangle(0, 0, 32, 32), new Rectangle((src.Width - sq) / 2, 0, sq, sq), GraphicsUnit.Pixel);
                        }
                        return Icon.FromHandle(pic.GetHicon());
                    }
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(18, 14, 10))) g.FillEllipse(b, 0, 0, 31, 31);
                    using (Pen p = new Pen(Gold, 1.5f)) g.DrawEllipse(p, 1.5f, 1.5f, 28, 28);
                    PointF[] pts = new PointF[8];
                    for (int i = 0; i < 8; i++) { double a = (-90 + i * 45) * Math.PI / 180.0; float r = i % 2 == 0 ? 11f : 3f; pts[i] = new PointF(15.5f + (float)Math.Cos(a) * r, 15.5f + (float)Math.Sin(a) * r); }
                    using (SolidBrush b = new SolidBrush(Gold)) g.FillPolygon(b, pts);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        // ---- mouse ----------------------------------------------------------------------------
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.Location;
            bool hand = _mode != Mode.Working && _closeBox.Contains(_mouse);
            foreach (Btn b in _buttons) if (b.R.Contains(_mouse)) hand = true;
            Cursor = hand ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { _mouse = new Point(-1, -1); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            foreach (Btn b in _buttons) if (b.R.Contains(e.Location)) { b.Act(); return; }
            if (_mode != Mode.Working && _closeBox.Contains(e.Location)) { Close(); return; }
            ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);      // drag the window anywhere
        }

        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape && _mode != Mode.Working) Close(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_mode == Mode.Working && !_workDone) e.Cancel = true;                  // never stop half-way
            base.OnFormClosing(e);
        }

        // ---- still pictures of the window, for checking the look without clicking through it ----
        public void SaveShot(string path, string what, float seconds)
        {
            if (what == "working") { SetMode(Mode.Working, "Installing Adventurism", "Il2CppAssembly-CSharp.dll"); _progress = 0.62f; _file = "Il2Cpp__forsaken.dll"; _workStart = 0f; }
            else if (what == "installed") SetMode(Mode.Installed, "Adventurism is installed.", "Start the game and press F6 for the menu.");
            else if (what == "ready") SetMode(Mode.Ready, "Ready to install.", "Third-person camera, minimap and the F6 menu. For solo play.");
            else if (what == "update") { _offer = new Engine.Remote(); _offer.Version = "1.0.1"; _offer.Notes = "Minimap: thin ring is back. Camera: smoother on stairs."; ShowInstalled(); }
            else if (what == "done") { _job = 0; SetMode(Mode.Working, "Installing Adventurism", ""); _progress = 1f; _workStart = -10f; _workDone = true; }
            for (float t = 0f; t < seconds; t += 1f / 60f) Step(1f / 60f);
            using (Bitmap bmp = new Bitmap(W, H))
            {
                using (Graphics g = Graphics.FromImage(bmp)) Render(g);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Engine.Root = Path.GetDirectoryName(Application.ExecutablePath);
            string quiet = null, log = null, shot = null, shotWhat = "ready"; float shotAt = 3f;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--dir" && i + 1 < args.Length) Engine.Root = args[++i];
                else if (args[i] == "--install" || args[i] == "--uninstall" || args[i] == "--update" || args[i] == "--check") quiet = args[i];
                else if (args[i] == "--feed" && i + 1 < args.Length) Engine.Feed = args[++i];
                else if (args[i] == "--log" && i + 1 < args.Length) log = args[++i];
                else if (args[i] == "--shot" && i + 3 < args.Length) { shot = args[++i]; shotWhat = args[++i]; shotAt = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); }
            }
            if (quiet != null)
            {
                // no window: used for testing and for anyone who wants to script it
                string result;
                int code = 0;
                try
                {
                    if (!Engine.InGameFolder) throw new InvalidOperationException(Engine.GameExe + " is not in " + Engine.Root);
                    if (Engine.GameRunning && quiet != "--update") throw new InvalidOperationException("The game is running.");
                    result = "OK " + quiet;
                    if (quiet == "--install") Engine.Install(delegate { });
                    else if (quiet == "--uninstall") Engine.Uninstall(delegate { });
                    else
                    {
                        Engine.Remote r = Engine.Check();
                        result += " remote=" + r.Version + " loader=" + r.Loader + " installed=" + Engine.InstalledVersion() + " newer=" + Engine.IsNewer(r);
                        if (quiet == "--update") { if (!Engine.IsNewer(r)) throw new InvalidOperationException("Already up to date."); Engine.Update(r, delegate { }); }
                    }
                }
                catch (Exception e) { result = "FAILED " + quiet + ": " + e.Message; code = 1; }
                if (log != null) File.AppendAllText(log, result + "\r\n");
                return code;
            }
            Application.EnableVisualStyles();
            if (shot != null) { using (Stage s = new Stage(false)) s.SaveShot(shot, shotWhat, shotAt); return 0; }
            Application.Run(new Stage(true));
            return 0;
        }
    }
}
