// DropIsland v4.0 - dao noi truyen file/thu muc ma hoa giua nhieu may Windows
// .NET Framework 4.8 WinForms, bien dich thanh 1 file duy nhat bang csc.exe (C# 5):
//   csc /nologo /target:winexe /win32icon:assets\dropisland.ico /out:DropIsland.exe
//       /resource:assets\blackhole.png,DropIsland.blackhole.png
//       /resource:assets\dropisland.ico,DropIsland.app.ico
//       DropIsland.cs
// Giao thuc TCP cong 18793:
//   - ProtoV2 enc=1 (bat buoc 100%): ECDH P-256 + AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC),
//     mutual nonce auth, keep-alive batch, streaming SHA256, Resume khi rot mang.
// Kham pha UDP cong 18794 (dung chung 1 socket sharedUdp):
//   "DROPISLAND_PING" -> "DROPISLAND_PONG <safeName> <port> <machineId> v2"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DropIsland
{
    static class L
    {
        public static string Current = "en";
        public static bool IsVi { get { return Current == "vi"; } }
        public static string T(string en, string vi) { return Current == "vi" ? vi : en; }
    }

    enum ConnState { Online, Unstable, Offline }

    class Config
    {
        public string MachineId = "";
        public string Name = Environment.MachineName;
        public string ReceiveDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DropIsland");
        public int Port = 18793;
        public bool AlwaysOnTop = true;
        public bool Locked = false;
        public int X = -1, Y = 8;
        public string Language = "en";       // "en" (default) | "vi"
        public string Style = "blackhole";   // "blackhole" | "storm"
        public string Scale = "medium";      // "small" (72) | "medium" (96) | "large" (120) | "xlarge" (144)
        public bool HasStyleKey = false;
        public bool HasScaleKey = false;
        public int SavedBaseSize = 0;
        public int IdleOpacity = 100;        // 50..100 (% do mo khi ranh)
        public bool HotkeyEnabled = true;
        public string HotkeyCombo = "CTRLx2"; // "CTRLx2" (mac dinh) hoac to hop nhu "Ctrl+Shift+D"
        public bool SoundEnabled = true;     // am thanh thong bao nhe khi nhan xong / loi
        public bool SubfolderBySender = false; // tu chia thu muc con theo ten may gui
        public string DuplicatePolicy = "rename"; // "rename" | "overwrite" | "skip"
        public bool KeepPartForResume = true;     // giu .part khi rot mang de Resume
        public int PartExpireHours = 24;          // tu don .part qua han (gio)
        public bool ConfirmLargeFiles = false;    // hoi xac nhan truoc khi nhan file lon
        public int LargeFileThresholdMB = 1024;   // nguong MB de hoi xac nhan (mac dinh 1024 MB = 1 GB)
        public Dictionary<string, string> Peers = new Dictionary<string, string>();       // manual/legacy peer.<Name>=<host>
        public Dictionary<string, string> PairedPeers = new Dictionary<string, string>(); // paired.<id>=<rawName>|<host>|<port>
        public Dictionary<string, string> PeerKeys = new Dictionary<string, string>();    // peerkey.<id>=<base64 32B>
        public HashSet<string> RevokedIds = new HashSet<string>();                         // revoked.<id>=1
        public Dictionary<string, string> Aliases = new Dictionary<string, string>();     // alias.<id>=<ten hien thi rieng>

        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt"); } }

        public static string NormalizeLanguage(string s)
        {
            if (string.IsNullOrEmpty(s)) return "en";
            s = s.Trim().ToLowerInvariant();
            if (s == "vi" || s == "vietnamese" || s == "tiengviet" || s == "tieng-viet") return "vi";
            return "en";
        }

        public static string NormalizeStyle(string s)
        {
            if (string.IsNullOrEmpty(s)) return "blackhole";
            s = s.Trim().ToLowerInvariant();
            if (s == "storm" || s == "bao-loc" || s == "baoloc") return "storm";
            return "blackhole";
        }

        public static string NormalizeDuplicatePolicy(string s)
        {
            if (string.IsNullOrEmpty(s)) return "rename";
            s = s.Trim().ToLowerInvariant();
            if (s == "overwrite" || s == "ghide") return "overwrite";
            if (s == "skip" || s == "boqua") return "skip";
            return "rename";
        }

        public static string NormalizeScale(string s)
        {
            if (string.IsNullOrEmpty(s)) return "medium";
            s = s.Trim().ToLowerInvariant();
            if (s == "small" || s == "nho" || s == "72" || s == "54") return "small";
            if (s == "large" || s == "lon" || s == "120") return "large";
            if (s == "xlarge" || s == "xl" || s == "ratlon" || s == "144") return "xlarge";
            return "medium";
        }

        public static int ScaleToBaseSize(string scale)
        {
            switch (NormalizeScale(scale))
            {
                case "small": return 72;
                case "large": return 120;
                case "xlarge": return 144;
                default: return 96;
            }
        }

        public static int ScaleToExpandedSize(string scale)
        {
            switch (NormalizeScale(scale))
            {
                case "small": return 104;
                case "large": return 164;
                case "xlarge": return 192;
                default: return 136;
            }
        }

        public static int LegacyBaseSizeForScale(bool hasScaleKey, string scale)
        {
            if (!hasScaleKey) return 54;
            switch (NormalizeScale(scale))
            {
                case "small": return 54;
                case "large": return 96;
                case "xlarge": return 120;
                default: return 76;
            }
        }

        public static Config Load()
        {
            return LoadFrom(FilePath, true);
        }

        public static Config LoadFrom(string path, bool autoCreateId)
        {
            var c = new Config();
            try
            {
                if (File.Exists(path))
                    foreach (var line in File.ReadAllLines(path))
                    {
                        var i = line.IndexOf('='); if (i < 0) continue;
                        var k = line.Substring(0, i).Trim(); var v = line.Substring(i + 1).Trim();
                        if (k == "id") c.MachineId = v;
                        else if (k == "name") c.Name = v;
                        else if (k == "receiveDir") c.ReceiveDir = v;
                        else if (k == "port") int.TryParse(v, out c.Port);
                        else if (k == "alwaysOnTop") c.AlwaysOnTop = v == "1";
                        else if (k == "locked") c.Locked = v == "1";
                        else if (k == "x") int.TryParse(v, out c.X);
                        else if (k == "y") int.TryParse(v, out c.Y);
                        else if (k == "language") c.Language = NormalizeLanguage(v);
                        else if (k == "style") { c.Style = NormalizeStyle(v); c.HasStyleKey = true; }
                        else if (k == "scale") { c.Scale = NormalizeScale(v); c.HasScaleKey = true; }
                        else if (k == "baseSize") int.TryParse(v, out c.SavedBaseSize);
                        else if (k == "idleOpacity") { int op; if (int.TryParse(v, out op)) c.IdleOpacity = Math.Max(50, Math.Min(100, op)); }
                        else if (k == "hotkeyEnabled") c.HotkeyEnabled = v != "0";
                        else if (k == "hotkeyCombo") c.HotkeyCombo = HotkeyHelper.NormalizeCombo(v);
                        else if (k == "soundEnabled") c.SoundEnabled = v != "0";
                        else if (k == "subfolderBySender") c.SubfolderBySender = v == "1";
                        else if (k == "duplicatePolicy") c.DuplicatePolicy = NormalizeDuplicatePolicy(v);
                        else if (k == "keepPartForResume") c.KeepPartForResume = v != "0";
                        else if (k == "partExpireHours") { int h; if (int.TryParse(v, out h)) c.PartExpireHours = Math.Max(1, Math.Min(168, h)); }
                        else if (k == "confirmLargeFiles") c.ConfirmLargeFiles = v == "1";
                        else if (k == "largeFileThresholdMB") { int mb; if (int.TryParse(v, out mb)) c.LargeFileThresholdMB = Math.Max(10, Math.Min(102400, mb)); }
                        else if (k.StartsWith("peer.")) c.Peers[k.Substring(5)] = v;
                        else if (k.StartsWith("paired.")) c.PairedPeers[k.Substring(7)] = v;
                        else if (k.StartsWith("peerkey.")) c.PeerKeys[k.Substring(8)] = v;
                        else if (k.StartsWith("revoked.") && v == "1") c.RevokedIds.Add(k.Substring(8));
                        else if (k.StartsWith("alias.")) c.Aliases[k.Substring(6)] = v;
                    }
            }
            catch { }
            if (autoCreateId && string.IsNullOrEmpty(c.MachineId))
            {
                c.MachineId = Guid.NewGuid().ToString("N").Substring(0, 16);
                c.SaveTo(path); // Ghi ben machineId ngay lan dau chay
            }
            return c;
        }

        public void Save()
        {
            SaveTo(FilePath);
        }

        public void SaveTo(string path)
        {
            try
            {
                int curBase = ScaleToBaseSize(Scale);
                var sb = new StringBuilder();
                if (!string.IsNullOrEmpty(MachineId)) sb.AppendLine("id=" + MachineId);
                sb.AppendLine("name=" + Name);
                sb.AppendLine("receiveDir=" + ReceiveDir);
                sb.AppendLine("port=" + Port);
                sb.AppendLine("alwaysOnTop=" + (AlwaysOnTop ? "1" : "0"));
                sb.AppendLine("locked=" + (Locked ? "1" : "0"));
                sb.AppendLine("x=" + X);
                sb.AppendLine("y=" + Y);
                sb.AppendLine("language=" + NormalizeLanguage(Language));
                sb.AppendLine("style=" + NormalizeStyle(Style));
                sb.AppendLine("scale=" + NormalizeScale(Scale));
                sb.AppendLine("baseSize=" + curBase);
                sb.AppendLine("idleOpacity=" + Math.Max(50, Math.Min(100, IdleOpacity)));
                sb.AppendLine("hotkeyEnabled=" + (HotkeyEnabled ? "1" : "0"));
                sb.AppendLine("hotkeyCombo=" + HotkeyHelper.NormalizeCombo(HotkeyCombo));
                sb.AppendLine("soundEnabled=" + (SoundEnabled ? "1" : "0"));
                sb.AppendLine("subfolderBySender=" + (SubfolderBySender ? "1" : "0"));
                sb.AppendLine("duplicatePolicy=" + NormalizeDuplicatePolicy(DuplicatePolicy));
                sb.AppendLine("keepPartForResume=" + (KeepPartForResume ? "1" : "0"));
                sb.AppendLine("partExpireHours=" + Math.Max(1, Math.Min(168, PartExpireHours)));
                sb.AppendLine("confirmLargeFiles=" + (ConfirmLargeFiles ? "1" : "0"));
                sb.AppendLine("largeFileThresholdMB=" + Math.Max(10, Math.Min(102400, LargeFileThresholdMB)));
                foreach (var p in Peers) sb.AppendLine("peer." + p.Key + "=" + p.Value);
                foreach (var pp in PairedPeers) sb.AppendLine("paired." + pp.Key + "=" + pp.Value);
                foreach (var pk in PeerKeys) if (!string.IsNullOrEmpty(pk.Value)) sb.AppendLine("peerkey." + pk.Key + "=" + pk.Value);
                foreach (var rv in RevokedIds) if (!string.IsNullOrEmpty(rv)) sb.AppendLine("revoked." + rv + "=1");
                foreach (var a in Aliases) if (!string.IsNullOrEmpty(a.Value)) sb.AppendLine("alias." + a.Key + "=" + a.Value);
                File.WriteAllText(path, sb.ToString());
                SavedBaseSize = curBase;
            }
            catch { }
        }
    }

    static class HotkeyHelper
    {
        public static string NormalizeCombo(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "CTRLx2";
            string s = raw.Trim();
            if (s.Equals("CTRLx2", StringComparison.OrdinalIgnoreCase)) return "CTRLx2";
            bool isDbl, c, a, sh; int vk;
            if (!Parse(s, out isDbl, out c, out a, out sh, out vk)) return "CTRLx2";
            if (isDbl) return "CTRLx2";
            var sb = new StringBuilder();
            if (c) sb.Append("Ctrl+");
            if (a) sb.Append("Alt+");
            if (sh) sb.Append("Shift+");
            sb.Append(((Keys)vk).ToString());
            return sb.ToString();
        }

        public static bool Parse(string combo, out bool isDoubleCtrl, out bool needCtrl, out bool needAlt, out bool needShift, out int vk)
        {
            isDoubleCtrl = false; needCtrl = false; needAlt = false; needShift = false; vk = 0;
            if (string.IsNullOrWhiteSpace(combo) || combo.Trim().Equals("CTRLx2", StringComparison.OrdinalIgnoreCase))
            {
                isDoubleCtrl = true;
                return true;
            }
            string[] parts = combo.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            string keyName = "";
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || t.Equals("Control", StringComparison.OrdinalIgnoreCase)) needCtrl = true;
                else if (t.Equals("Alt", StringComparison.OrdinalIgnoreCase) || t.Equals("Menu", StringComparison.OrdinalIgnoreCase)) needAlt = true;
                else if (t.Equals("Shift", StringComparison.OrdinalIgnoreCase)) needShift = true;
                else keyName = t;
            }
            if ((!needCtrl && !needAlt && !needShift) || string.IsNullOrEmpty(keyName)) return false;
            Keys k;
            if (!Enum.TryParse(keyName, true, out k)) return false;
            if (k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
                k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
                k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu ||
                k == Keys.LWin || k == Keys.RWin || k == Keys.None)
                return false;
            vk = (int)k;
            return vk > 0 && vk < 256;
        }

        public static string FormatFromKeyEvent(KeyEventArgs e)
        {
            Keys k = e.KeyCode;
            if (k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
                k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
                k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu ||
                k == Keys.LWin || k == Keys.RWin || k == Keys.None)
                return "";
            if (!e.Control && !e.Alt && !e.Shift) return "";
            var sb = new StringBuilder();
            if (e.Control) sb.Append("Ctrl+");
            if (e.Alt) sb.Append("Alt+");
            if (e.Shift) sb.Append("Shift+");
            sb.Append(k.ToString());
            return sb.ToString();
        }

        public static string DisplayLabel(string combo)
        {
            string n = NormalizeCombo(combo);
            return n == "CTRLx2" ? L.T("Double-tap Ctrl (default)", "Nhấn Ctrl 2 lần (mặc định)") : n;
        }
    }

    enum RouteKind { Unknown, Lan, Tailscale }

    static class RouteHelper
    {
        public static RouteKind ClassifyHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return RouteKind.Unknown;
            string h = host.Trim().ToLowerInvariant();
            if (h.EndsWith(".ts.net") || h.Contains(".tail")) return RouteKind.Tailscale;
            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    if (IPAddress.IsLoopback(ip)) return RouteKind.Lan;
                    byte[] b = ip.GetAddressBytes();
                    // Tailscale IPv6 ULA: fd7a:115c:a1e0::/48
                    if (b.Length == 16 && b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0)
                        return RouteKind.Tailscale;
                    if (ip.IsIPv6LinkLocal || (b.Length == 16 && (b[0] & 0xfe) == 0xfc))
                        return RouteKind.Lan;
                    return RouteKind.Unknown;
                }
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    byte[] b = ip.GetAddressBytes();
                    // Tailscale CGNAT: 100.64.0.0/10
                    if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return RouteKind.Tailscale;
                    // Loopback (may ao test cung may), RFC1918 LAN, link-local
                    if (b[0] == 127 || b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                        (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254))
                        return RouteKind.Lan;
                    return RouteKind.Unknown;
                }
            }
            return RouteKind.Unknown;
        }

        public static string LabelOf(RouteKind rk)
        {
            if (rk == RouteKind.Lan) return "WiFi";
            if (rk == RouteKind.Tailscale) return "Tailscale";
            return "";
        }

        public static Color DotColorOf(RouteKind rk)
        {
            if (rk == RouteKind.Lan) return Color.FromArgb(34, 197, 94);       // xanh la (#22C55E)
            if (rk == RouteKind.Tailscale) return Color.FromArgb(249, 115, 22); // cam (#F97316)
            return Color.FromArgb(148, 163, 184);
        }

        public static void DrawRoutePill(Graphics g, float centerX, float topY, RouteKind rk, float dimAlpha, float fontPt, int pillH, out RectangleF drawnRect)
        {
            drawnRect = RectangleF.Empty;
            string text = LabelOf(rk);
            if (text.Length == 0) return;
            using (var font = new Font("Segoe UI", fontPt, FontStyle.Bold))
            {
                SizeF ts = g.MeasureString(text, font);
                float dotD = 7.0f;
                float padL = 7.0f, gap = 4.5f, padR = 7.5f;
                float pw = (float)Math.Ceiling(padL + dotD + gap + ts.Width + padR);
                float ph = pillH;
                float lx = centerX - pw * 0.5f;
                float rr = ph * 0.5f;
                Color dotCol = DotColorOf(rk);
                drawnRect = new RectangleF(lx, topY, pw, ph);
                using (var path = new GraphicsPath())
                {
                    path.AddArc(lx, topY, rr * 2f, ph, 90, 180);
                    path.AddArc(lx + pw - rr * 2f, topY, rr * 2f, ph, 270, 180);
                    path.CloseFigure();
                    using (var bg = new SolidBrush(Color.FromArgb((int)(230 * dimAlpha), 15, 23, 42)))
                    using (var bd = new Pen(Color.FromArgb((int)((rk == RouteKind.Tailscale ? 175 : 155) * dimAlpha), dotCol.R, dotCol.G, dotCol.B), 1.05f))
                    using (var db = new SolidBrush(Color.FromArgb((int)(255 * dimAlpha), dotCol.R, dotCol.G, dotCol.B)))
                    using (var wb = new SolidBrush(Color.FromArgb((int)(255 * dimAlpha), 248, 250, 252)))
                    using (var fmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                    {
                        g.FillPath(bg, path);
                        g.DrawPath(bd, path);
                        g.FillEllipse(db, lx + padL, topY + (ph - dotD) * 0.5f, dotD, dotD);
                        g.DrawString(text, font, wb, new RectangleF(lx + padL + dotD + gap, topY + 0.3f, pw - (padL + dotD + gap) + 2f, ph), fmt);
                    }
                }
            }
        }
    }

    class PeerInfo
    {
        public string Id = "";           // machineId co dinh (hoac "legacy:<name>" / "cfg:<name>")
        public string RawName = "";      // ten may tu dong phat qua mang
        public string Host = "";         // IP hoac hostname Tailscale
        public int Port = 18793;
        public bool FromConfig = false;
        public bool SupportsV2 = false;  // quang ba "v2" trong DROPISLAND_PONG
        public DateTime LastSeenUtc = DateTime.MinValue;
        public DateTime LastLanSeenUtc = DateTime.MinValue;
    }

    class TransferEntry
    {
        public bool IsDir = false;
        public string FullPath = "";
        public string RelPath = "";      // dung dau '/'
        public string RootName = "";     // ten thu muc goc hoac ten file le
        public long Size = 0;
    }

    enum ItemStatus { Queued, Active, Done, Failed, Cancelled }

    class TransferItemState
    {
        public string ItemId = Guid.NewGuid().ToString("N").Substring(0, 8);
        public TransferEntry Entry = null;
        public string DisplayName = "";
        public long BytesDone = 0;
        public long TotalBytes = 0;
        public ItemStatus Status = ItemStatus.Queued;
        public string ErrorReason = "";
        public volatile bool CancelRequested = false;
        public string DestPath = "";
        public string SourcePath = "";
        public bool IsDir = false;
    }

    class TransferJob
    {
        public string JobId = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Direction = "send"; // "send" | "receive"
        public string BatchId = "";
        public string PeerId = "";
        public string PeerName = "";
        public string PeerHost = "";
        public int PeerPort = 18793;
        public bool PeerSupportsV2 = false;
        public bool Encrypted = false;
        public List<TransferItemState> Items = new List<TransferItemState>();
        public string[] OriginalPaths = new string[0];
        public long TotalBytes = 0;
        public long BytesDone = 0;
        public double SpeedBytesPerSec = 0.0;
        public double EtaSeconds = -1.0;
        public ItemStatus Status = ItemStatus.Queued;
        public volatile bool CancelRequested = false;
        public TcpClient ActiveClient = null;
        public DateTime CreatedAt = DateTime.Now;
        public DateTime FinishedAt = DateTime.MinValue;
    }

    class SpeedMeter
    {
        struct Sample { public long Ms; public long Bytes; }
        readonly List<Sample> samples = new List<Sample>();
        double ewmaBps = 0.0;
        long lastCalcMs = 0;
        const long WINDOW_MS = 1200;

        public void Reset()
        {
            samples.Clear();
            ewmaBps = 0.0;
            lastCalcMs = Environment.TickCount;
        }

        public double Update(long totalBytesDone, long totalBytes, out double etaSec)
        {
            long now = Environment.TickCount;
            samples.Add(new Sample { Ms = now, Bytes = totalBytesDone });
            while (samples.Count > 2 && unchecked(now - samples[0].Ms) > WINDOW_MS)
                samples.RemoveAt(0);

            if (samples.Count >= 2)
            {
                long dtMs = unchecked(samples[samples.Count - 1].Ms - samples[0].Ms);
                long dBytes = samples[samples.Count - 1].Bytes - samples[0].Bytes;
                if (dtMs >= 80 && dBytes >= 0)
                {
                    double inst = dBytes * 1000.0 / dtMs;
                    if (ewmaBps <= 0.001) ewmaBps = inst;
                    else if (unchecked(now - lastCalcMs) >= 120)
                        ewmaBps = ewmaBps * 0.65 + inst * 0.35;
                    lastCalcMs = now;
                }
            }
            if (ewmaBps > 1.0 && totalBytes > totalBytesDone)
                etaSec = (totalBytes - totalBytesDone) / ewmaBps;
            else
                etaSec = -1.0;
            return ewmaBps;
        }
    }

    static class PairCrypto
    {
        public static ECDiffieHellmanCng GenerateKeyPair(out string pubB64)
        {
            var ecdh = new ECDiffieHellmanCng(256);
            ecdh.KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash;
            ecdh.HashAlgorithm = CngAlgorithm.Sha256;
            pubB64 = Convert.ToBase64String(ecdh.PublicKey.ToByteArray());
            return ecdh;
        }

        public static byte[] DerivePairingMasterKey(ECDiffieHellmanCng myKey, string otherPubB64, string sid, string code6)
        {
            byte[] otherBlob = Convert.FromBase64String(otherPubB64);
            using (CngKey otherKey = CngKey.Import(otherBlob, CngKeyBlobFormat.EccPublicBlob))
            {
                byte[] ecdhSecret = myKey.DeriveKeyMaterial(otherKey);
                byte[] meta = Encoding.UTF8.GetBytes(":" + (sid ?? "") + ":" + (code6 ?? "").Trim());
                byte[] combined = new byte[ecdhSecret.Length + meta.Length];
                Buffer.BlockCopy(ecdhSecret, 0, combined, 0, ecdhSecret.Length);
                Buffer.BlockCopy(meta, 0, combined, ecdhSecret.Length, meta.Length);
                using (var sha = SHA256.Create())
                    return sha.ComputeHash(combined);
            }
        }

        public static byte[] ComputeHmacBytes(byte[] key, byte[] data)
        {
            using (var h = new HMACSHA256(key))
                return h.ComputeHash(data);
        }

        public static byte[] ComputeHmacBytes(byte[] key, string message)
        {
            return ComputeHmacBytes(key, Encoding.UTF8.GetBytes(message ?? ""));
        }

        public static string ComputeHmacHex(byte[] key, string message)
        {
            return BitConverter.ToString(ComputeHmacBytes(key, message)).Replace("-", "").ToLowerInvariant();
        }

        public static byte[] DerivePeerKey(byte[] pairingMasterKey)
        {
            return ComputeHmacBytes(pairingMasterKey, "DROPISLAND_PEER_KEY_V1");
        }

        public static byte[] DeriveSessionKey(byte[] peerKey, string label, byte[] cNonce, byte[] sNonce)
        {
            byte[] lbl = Encoding.UTF8.GetBytes(label);
            byte[] buf = new byte[lbl.Length + cNonce.Length + sNonce.Length];
            Buffer.BlockCopy(lbl, 0, buf, 0, lbl.Length);
            Buffer.BlockCopy(cNonce, 0, buf, lbl.Length, cNonce.Length);
            Buffer.BlockCopy(sNonce, 0, buf, lbl.Length + cNonce.Length, sNonce.Length);
            return ComputeHmacBytes(peerKey, buf);
        }

        public static byte[] RandomBytes(int count)
        {
            byte[] b = new byte[count];
            using (var rng = new RNGCryptoServiceProvider())
                rng.GetBytes(b);
            return b;
        }

        public static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ b[i]);
            return diff == 0;
        }

        public static bool ConstantTimeEqualsHex(string a, string b)
        {
            if (a == null || b == null) return false;
            string aa = a.Trim().ToLowerInvariant();
            string bb = b.Trim().ToLowerInvariant();
            if (aa.Length != bb.Length) return false;
            int diff = 0;
            for (int i = 0; i < aa.Length; i++) diff |= (aa[i] ^ bb[i]);
            return diff == 0;
        }
    }

    // Encrypted framed channel: AES-256-CBC (PKCS7) + HMAC-SHA256 (Encrypt-then-MAC)
    // Wire: [4B BE totalLen][16B IV][ciphertext][32B HMAC(macKey, 8B BE seq || IV || ciphertext)]
    class EncryptedChannel
    {
        public const byte FRAME_HEADER = 0x01;
        public const byte FRAME_DATA   = 0x02;
        public const byte FRAME_EOF    = 0x03;
        public const byte FRAME_ACK    = 0x04;
        public const byte FRAME_BYE    = 0x05;
        public const byte FRAME_CANCEL = 0x06;
        public const byte FRAME_RESUME = 0x07;
        public const int MAX_FRAME_LEN = 1024 * 1024;

        readonly Stream stream;
        readonly byte[] encKey;
        readonly byte[] macKey;
        readonly RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider();
        ulong sendSeq = 0;
        ulong recvSeq = 0;

        public EncryptedChannel(Stream stream, byte[] encKey, byte[] macKey)
        {
            this.stream = stream;
            this.encKey = encKey;
            this.macKey = macKey;
        }

        static void WriteUInt32BE(byte[] buf, int off, uint val)
        {
            buf[off]     = (byte)((val >> 24) & 0xff);
            buf[off + 1] = (byte)((val >> 16) & 0xff);
            buf[off + 2] = (byte)((val >> 8) & 0xff);
            buf[off + 3] = (byte)(val & 0xff);
        }

        static uint ReadUInt32BE(byte[] buf, int off)
        {
            return ((uint)buf[off] << 24) | ((uint)buf[off + 1] << 16) | ((uint)buf[off + 2] << 8) | buf[off + 3];
        }

        static void WriteUInt64BE(byte[] buf, int off, ulong val)
        {
            buf[off]     = (byte)((val >> 56) & 0xff);
            buf[off + 1] = (byte)((val >> 48) & 0xff);
            buf[off + 2] = (byte)((val >> 40) & 0xff);
            buf[off + 3] = (byte)((val >> 32) & 0xff);
            buf[off + 4] = (byte)((val >> 24) & 0xff);
            buf[off + 5] = (byte)((val >> 16) & 0xff);
            buf[off + 6] = (byte)((val >> 8) & 0xff);
            buf[off + 7] = (byte)(val & 0xff);
        }

        static bool ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, offset + got, count - got);
                if (n <= 0)
                {
                    if (got == 0) return false;
                    throw new EndOfStreamException(L.T("Connection closed unexpectedly", "Kết nối đóng giữa chừng"));
                }
                got += n;
            }
            return true;
        }

        public byte[] BuildFrameBytes(byte frameType, byte[] payload, int offset, int count)
        {
            if (payload == null) { payload = new byte[0]; offset = 0; count = 0; }
            byte[] plain = new byte[1 + count];
            plain[0] = frameType;
            if (count > 0) Buffer.BlockCopy(payload, offset, plain, 1, count);

            byte[] iv = new byte[16];
            rng.GetBytes(iv);
            byte[] cipher;
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (var enc = aes.CreateEncryptor())
                    cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
            }

            byte[] macInput = new byte[8 + 16 + cipher.Length];
            WriteUInt64BE(macInput, 0, sendSeq++);
            Buffer.BlockCopy(iv, 0, macInput, 8, 16);
            Buffer.BlockCopy(cipher, 0, macInput, 24, cipher.Length);
            byte[] tag = PairCrypto.ComputeHmacBytes(macKey, macInput);

            int totalPayloadLen = 16 + cipher.Length + 32;
            byte[] frame = new byte[4 + totalPayloadLen];
            WriteUInt32BE(frame, 0, (uint)totalPayloadLen);
            Buffer.BlockCopy(iv, 0, frame, 4, 16);
            Buffer.BlockCopy(cipher, 0, frame, 20, cipher.Length);
            Buffer.BlockCopy(tag, 0, frame, 20 + cipher.Length, 32);
            return frame;
        }

        public void WriteFrame(byte frameType, byte[] payload, int offset, int count)
        {
            byte[] frame = BuildFrameBytes(frameType, payload, offset, count);
            stream.Write(frame, 0, frame.Length);
        }

        public void WriteFrameString(byte frameType, string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text ?? "");
            WriteFrame(frameType, b, 0, b.Length);
        }

        public bool ReadFrame(out byte frameType, out byte[] payload)
        {
            frameType = 0;
            payload = new byte[0];
            byte[] lenBuf = new byte[4];
            if (!ReadExact(stream, lenBuf, 0, 4)) return false;
            uint totalLen = ReadUInt32BE(lenBuf, 0);
            if (totalLen <= 48 || totalLen > MAX_FRAME_LEN)
                throw new InvalidDataException(L.T("Invalid encrypted frame length: ", "Độ dài frame mã hóa không hợp lệ: ") + totalLen);

            byte[] body = new byte[totalLen];
            if (!ReadExact(stream, body, 0, (int)totalLen))
                throw new EndOfStreamException(L.T("Incomplete encrypted frame data", "Thiếu dữ liệu frame mã hóa"));

            int cipherLen = (int)totalLen - 16 - 32;
            byte[] iv = new byte[16];
            byte[] cipher = new byte[cipherLen];
            byte[] tag = new byte[32];
            Buffer.BlockCopy(body, 0, iv, 0, 16);
            Buffer.BlockCopy(body, 16, cipher, 0, cipherLen);
            Buffer.BlockCopy(body, 16 + cipherLen, tag, 0, 32);

            byte[] macInput = new byte[8 + 16 + cipherLen];
            WriteUInt64BE(macInput, 0, recvSeq++);
            Buffer.BlockCopy(iv, 0, macInput, 8, 16);
            Buffer.BlockCopy(cipher, 0, macInput, 24, cipherLen);
            byte[] expectedTag = PairCrypto.ComputeHmacBytes(macKey, macInput);

            if (!PairCrypto.ConstantTimeEquals(expectedTag, tag))
                throw new CryptographicException(L.T("HMAC verification failed (data tampered or wrong key)", "Xác thực HMAC thất bại (dữ liệu bị sửa đổi hoặc sai khóa)"));

            byte[] plain;
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor())
                    plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            }
            if (plain.Length < 1) throw new InvalidDataException(L.T("Empty frame after decryption", "Frame rỗng sau khi giải mã"));
            frameType = plain[0];
            payload = new byte[plain.Length - 1];
            if (payload.Length > 0) Buffer.BlockCopy(plain, 1, payload, 0, payload.Length);
            return true;
        }
    }

    static class Net
    {
        public static void TuneSocket(TcpClient client, int connectTimeoutMs)
        {
            client.NoDelay = true;
            client.SendBufferSize = 512 * 1024;
            client.ReceiveBufferSize = 512 * 1024;
            client.SendTimeout = Math.Max(8000, connectTimeoutMs);
            client.ReceiveTimeout = 25000;
        }

        public static string ReadLineUtf8(Stream s, int maxBytes = 65536)
        {
            var hb = new List<byte>();
            int b;
            while ((b = s.ReadByte()) >= 0 && b != '\n')
            {
                if (b == '\r') continue;
                hb.Add((byte)b);
                if (hb.Count > maxBytes) throw new InvalidDataException(L.T("Header exceeds maximum size", "Header vượt quá giới hạn"));
            }
            if (hb.Count == 0 && b < 0) return "";
            return Encoding.UTF8.GetString(hb.ToArray());
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        public static string HashToHex(SHA256 sha)
        {
            sha.TransformFinalBlock(new byte[0], 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
        }

        public static TcpClient ConnectWithTimeout(string host, int port, int connectTimeoutMs)
        {
            var client = new TcpClient();
            var ar = client.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(connectTimeoutMs))
            {
                try { client.Close(); } catch { }
                throw new TimeoutException(L.T("Connection timed out (", "Hết thời gian chờ kết nối (") + (connectTimeoutMs / 1000.0).ToString("0.#") + "s)");
            }
            client.EndConnect(ar);
            TuneSocket(client, connectTimeoutMs);
            return client;
        }

        public static string ComputeSampleHash(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan))
            {
                byte[] buf = new byte[64 * 1024];
                int n = fs.Read(buf, 0, buf.Length);
                if (n > 0) sha.TransformBlock(buf, 0, n, null, 0);
                return HashToHex(sha);
            }
        }

        public static string ShortHash(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                return BitConverter.ToString(h, 0, 8).Replace("-", "").ToLowerInvariant();
            }
        }

        public static string PartPathFor(string destPath, string fromId, string relOrName, long size, string sampleHash)
        {
            string dir = Path.GetDirectoryName(destPath);
            string id = ShortHash((fromId ?? "") + "|" + (relOrName ?? "") + "|" + size + "|" + (sampleHash ?? ""));
            return Path.Combine(dir, ".di_" + id + ".part");
        }

        public static int CleanupExpiredParts(string rootDir, int expireHours)
        {
            int removed = 0;
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return 0;
            DateTime cutoff = DateTime.UtcNow.AddHours(-Math.Max(0, expireHours));
            try
            {
                var stack = new Stack<string>();
                stack.Push(rootDir);
                while (stack.Count > 0)
                {
                    string d = stack.Pop();
                    string[] files = new string[0];
                    try { files = Directory.GetFiles(d, ".di_*.part*"); } catch { }
                    for (int i = 0; i < files.Length; i++)
                    {
                        try
                        {
                            if (expireHours <= 0 || File.GetLastWriteTimeUtc(files[i]) < cutoff)
                            {
                                File.Delete(files[i]);
                                removed++;
                            }
                        }
                        catch { }
                    }
                    string[] subs = new string[0];
                    try { subs = Directory.GetDirectories(d); } catch { }
                    for (int i = 0; i < subs.Length; i++) stack.Push(subs[i]);
                }
            }
            catch { }
            return removed;
        }

        public static string BuildEntryHeader(TransferEntry entry, string from, string fromId, string batchId, int index, int total, string sampleHash = "")
        {
            string name = entry.IsDir ? Path.GetFileName(entry.FullPath.TrimEnd('\\', '/')) : Path.GetFileName(entry.FullPath);
            string relField = string.IsNullOrEmpty(entry.RelPath) ? "" : (",\"relPath\":\"" + JsonEscape(entry.RelPath) + "\"");
            string batchField = string.IsNullOrEmpty(batchId) ? "" : (",\"batchId\":\"" + JsonEscape(batchId) + "\"");
            string kindField = entry.IsDir ? ",\"kind\":\"dir\"" : ",\"kind\":\"file\"";
            string fromIdField = string.IsNullOrEmpty(fromId) ? "" : (",\"fromId\":\"" + JsonEscape(fromId) + "\"");
            string sampleField = string.IsNullOrEmpty(sampleHash) ? "" : (",\"sampleHash\":\"" + JsonEscape(sampleHash) + "\"");
            return "{\"name\":\"" + JsonEscape(name) + "\",\"size\":" + (entry.IsDir ? 0 : entry.Size) +
                   ",\"from\":\"" + JsonEscape(from) + "\"" + fromIdField + ",\"index\":" + index +
                   ",\"total\":" + total + kindField + relField + batchField + sampleField + "}\n";
        }

        public static EncryptedChannel ClientHandshakeV2Encrypted(NetworkStream ns, string fromId, string fromName, byte[] peerKey)
        {
            byte[] cNonce = PairCrypto.RandomBytes(16);
            string hello = "{\"proto\":2,\"enc\":1,\"fromId\":\"" + JsonEscape(fromId) + "\",\"from\":\"" + JsonEscape(fromName) +
                           "\",\"nonce\":\"" + Convert.ToBase64String(cNonce) + "\"}\n";
            byte[] hb = Encoding.UTF8.GetBytes(hello);
            ns.Write(hb, 0, hb.Length);
            ns.Flush();

            string srvLine = ReadLineUtf8(ns);
            if (string.IsNullOrEmpty(srvLine)) throw new IOException(L.T("Receiver closed connection during handshake", "Máy nhận đóng kết nối khi bắt tay"));
            if (srvLine.StartsWith("ERR ")) throw new IOException(L.T("Receiver replied: ", "Máy nhận trả lời: ") + srvLine);
            if (JsonGetLong(srvLine, "ok") != 1) throw new IOException(L.T("Encrypted handshake failed: ", "Bắt tay mã hóa thất bại: ") + srvLine);

            string sNonceB64 = JsonGet(srvLine, "nonce");
            string sAuthB64 = JsonGet(srvLine, "auth");
            if (string.IsNullOrEmpty(sNonceB64) || string.IsNullOrEmpty(sAuthB64))
                throw new CryptographicException(L.T("Handshake response missing nonce/auth", "Phản hồi bắt tay thiếu nonce/auth"));

            byte[] sNonce = Convert.FromBase64String(sNonceB64);
            byte[] sAuth = Convert.FromBase64String(sAuthB64);
            byte[] encKey = PairCrypto.DeriveSessionKey(peerKey, "ENC:", cNonce, sNonce);
            byte[] macKey = PairCrypto.DeriveSessionKey(peerKey, "MAC:", cNonce, sNonce);

            byte[] expectedSrvAuth = PairCrypto.ComputeHmacBytes(macKey,
                "SRV_AUTH:" + fromId + ":" + Convert.ToBase64String(cNonce) + ":" + sNonceB64);
            if (!PairCrypto.ConstantTimeEquals(expectedSrvAuth, sAuth))
                throw new CryptographicException(L.T("Receiver authentication failed (wrong key or spoofing)", "Xác thực máy nhận thất bại (sai khóa hoặc giả mạo)"));

            byte[] cliAuth = PairCrypto.ComputeHmacBytes(macKey,
                "CLI_AUTH:" + fromId + ":" + Convert.ToBase64String(cNonce) + ":" + sNonceB64);
            string cliResp = "{\"auth\":\"" + Convert.ToBase64String(cliAuth) + "\"}\n";
            byte[] cb = Encoding.UTF8.GetBytes(cliResp);
            ns.Write(cb, 0, cb.Length);
            ns.Flush();

            string okAuth = ReadLineUtf8(ns);
            if (!okAuth.StartsWith("OK AUTH"))
                throw new CryptographicException(L.T("Receiver rejected authentication: ", "Máy nhận từ chối xác thực: ") + okAuth);

            return new EncryptedChannel(ns, encKey, macKey);
        }

        public static string SendEntryEncrypted(EncryptedChannel ch, NetworkStream ns, TransferEntry entry, string from, string fromId,
            string batchId, int index, int total, Func<bool> isCancelled, Action<long> onBytesDelta, Action<long> onResumeOffset = null)
        {
            string sampleHash = (!entry.IsDir && entry.Size > 0) ? ComputeSampleHash(entry.FullPath) : "";
            string header = BuildEntryHeader(entry, from, fromId, batchId, index, total, sampleHash);
            ch.WriteFrameString(EncryptedChannel.FRAME_HEADER, header);
            ns.Flush();

            if (entry.IsDir)
            {
                byte dfType; byte[] dfPayload;
                if (!ch.ReadFrame(out dfType, out dfPayload) || dfType != EncryptedChannel.FRAME_ACK)
                    throw new IOException(L.T("Receiver did not send a valid ACK", "Máy nhận không gửi ACK hợp lệ"));
                string dAck = Encoding.UTF8.GetString(dfPayload);
                if (!dAck.StartsWith("OK")) throw new IOException(L.T("Receiver replied: ", "Máy nhận trả lời: ") + dAck);
                return "DIR";
            }

            byte rType; byte[] rPayload;
            if (!ch.ReadFrame(out rType, out rPayload))
                throw new IOException(L.T("Receiver closed connection before transfer", "Máy nhận đóng kết nối trước khi truyền file"));
            string rMsg = Encoding.UTF8.GetString(rPayload).Trim();
            if (rType == EncryptedChannel.FRAME_ACK)
            {
                if (rMsg.StartsWith("OK SKIPPED")) return "SKIPPED";
                throw new IOException(L.T("Receiver replied: ", "Máy nhận trả lời: ") + rMsg);
            }
            if (rType != EncryptedChannel.FRAME_RESUME)
                throw new IOException(L.T("Invalid pre-transfer response: ", "Phản hồi tiền truyền không hợp lệ: ") + rMsg);
            if (rMsg == "SKIP")
            {
                if (onBytesDelta != null && entry.Size > 0) onBytesDelta(entry.Size);
                return "SKIPPED";
            }
            if (rMsg.StartsWith("ERR ")) throw new IOException(L.T("Receiver replied: ", "Máy nhận trả lời: ") + rMsg);

            long resumeOffset = 0;
            if (rMsg.StartsWith("RESUME "))
                long.TryParse(rMsg.Substring(7).Trim(), out resumeOffset);
            if (resumeOffset < 0 || resumeOffset > entry.Size) resumeOffset = 0;

            string localSha = "";
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.SequentialScan))
            {
                byte[] buf = new byte[256 * 1024];
                if (resumeOffset > 0)
                {
                    if (onResumeOffset != null) onResumeOffset(resumeOffset);
                    long hashed = 0;
                    while (hashed < resumeOffset)
                    {
                        if (isCancelled != null && isCancelled())
                        {
                            try { ch.WriteFrameString(EncryptedChannel.FRAME_CANCEL, "cancelled"); ns.Flush(); } catch { }
                            throw new OperationCanceledException(L.T("Transfer cancelled", "Đã hủy truyền file"));
                        }
                        int toRead = (int)Math.Min(buf.Length, resumeOffset - hashed);
                        int nr = fs.Read(buf, 0, toRead);
                        if (nr <= 0) break;
                        sha.TransformBlock(buf, 0, nr, null, 0);
                        hashed += nr;
                    }
                    if (onBytesDelta != null) onBytesDelta(hashed);
                }

                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    if (isCancelled != null && isCancelled())
                    {
                        try { ch.WriteFrameString(EncryptedChannel.FRAME_CANCEL, "cancelled"); ns.Flush(); } catch { }
                        throw new OperationCanceledException(L.T("Transfer cancelled", "Đã hủy truyền file"));
                    }
                    sha.TransformBlock(buf, 0, n, null, 0);
                    ch.WriteFrame(EncryptedChannel.FRAME_DATA, buf, 0, n);
                    if (onBytesDelta != null) onBytesDelta(n);
                }
                localSha = HashToHex(sha);
            }
            ch.WriteFrameString(EncryptedChannel.FRAME_EOF, localSha);
            ns.Flush();

            byte fType;
            byte[] fPayload;
            if (!ch.ReadFrame(out fType, out fPayload) || fType != EncryptedChannel.FRAME_ACK)
                throw new IOException(L.T("Receiver did not send a valid ACK", "Máy nhận không gửi ACK hợp lệ"));
            string ack = Encoding.UTF8.GetString(fPayload);
            if (!ack.StartsWith("OK ")) throw new IOException(L.T("Receiver replied: ", "Máy nhận trả lời: ") + ack);
            string remoteSha = ack.Substring(3).Trim();
            if (!string.Equals(localSha, remoteSha, StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("SHA256 mismatch", "SHA256 không khớp"));
            return remoteSha;
        }

        public static string SanitizeFolderName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Unknown";
            string s = raw.Trim();
            foreach (char bad in Path.GetInvalidFileNameChars()) s = s.Replace(bad, '_');
            s = s.Replace('/', '_').Replace('\\', '_').Replace(':', '_');
            while (s.Contains("..")) s = s.Replace("..", "_");
            s = s.Trim(' ', '.');
            if (s.Length == 0 || s == "." || s == "..") return "Unknown";
            if (s.Length > 48) s = s.Substring(0, 48).Trim(' ', '.');
            return s.Length == 0 ? "Unknown" : s;
        }

        public static string GetReceiveBaseDir(string rootReceiveDir, bool subfolderBySender, string senderName)
        {
            string baseFull = Path.GetFullPath(rootReceiveDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!subfolderBySender || string.IsNullOrWhiteSpace(senderName)) return baseFull;
            string safe = SanitizeFolderName(senderName);
            string cand = Path.GetFullPath(Path.Combine(baseFull, safe));
            string prefix = baseFull + Path.DirectorySeparatorChar;
            if (!cand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return baseFull;
            return cand;
        }

        // Chong zip-slip / path traversal khi bung thu muc nhan
        public static string SafeResolveDest(string receiveDir, string relPath, string batchRootMapped)
        {
            if (string.IsNullOrEmpty(relPath)) return null;
            if (relPath.IndexOf('\0') >= 0) return null;
            string clean = relPath.Replace('\\', '/').TrimStart('/');
            if (clean.Length == 0) return null;
            if (clean.Contains(":")) return null;
            string[] segs = clean.Split('/');
            var safeSegs = new List<string>();
            for (int i = 0; i < segs.Length; i++)
            {
                string s = segs[i].Trim();
                if (s.Length == 0 || s == ".") continue;
                if (s == "..") return null;
                foreach (char bad in Path.GetInvalidFileNameChars())
                    if (s.IndexOf(bad) >= 0) return null;
                safeSegs.Add(s);
            }
            if (safeSegs.Count == 0) return null;
            if (!string.IsNullOrEmpty(batchRootMapped)) safeSegs[0] = batchRootMapped;

            string baseFull = Path.GetFullPath(receiveDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(baseFull, string.Join(Path.DirectorySeparatorChar.ToString(), safeSegs.ToArray())));
            string prefix = baseFull + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return candidate;
        }

        public static string JsonEscape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public static string JsonGet(string json, string key)
        {
            string pat = "\"" + key + "\":";
            int i = json.IndexOf(pat); if (i < 0) return "";
            i += pat.Length;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
            if (i >= json.Length || json[i] != '"') return "";
            i++;
            var sb = new StringBuilder();
            while (i < json.Length)
            {
                char ch = json[i++];
                if (ch == '\\' && i < json.Length) { sb.Append(json[i++]); continue; }
                if (ch == '"') break;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        public static long JsonGetLong(string json, string key)
        {
            string pat = "\"" + key + "\":";
            int i = json.IndexOf(pat); if (i < 0) return 0;
            i += pat.Length;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
            long v = 0;
            while (i < json.Length && char.IsDigit(json[i])) v = v * 10 + (json[i++] - '0');
            return v;
        }
    }

    class Notif
    {
        public string Kind = "";   // receive / send / error
        public string Title = "";
        public string Detail = "";
        public string Path = "";
        public string Peer = "";
        public string Extra = "";
        public string RetryPeerId = "";
        public string RetryPaths = ""; // cac duong dan cach nhau bang '|'
        public DateTime Time = DateTime.Now;
    }

    class OrbitSpark
    {
        public float RadiusFrac, AngleRad, AngularSpeed, SizeFrac, TailRad;
        public Color Col;
    }

    static class Win32
    {
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int ULW_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public static readonly IntPtr HWND_TOP = new IntPtr(0);
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true)] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] public static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll", ExactSpelling = true)] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hAfter, int X, int Y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint msg, uint action, IntPtr info);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern IntPtr GetTopWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        public const uint GW_HWNDNEXT = 2;
        public const int DWMWA_CLOAKED = 14;

        public static void PushBitmap(IntPtr hwnd, Bitmap bmp, int x, int y, byte alpha = 255)
        {
            IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, hBitmap = IntPtr.Zero, oldBitmap = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var ptSrc = new POINT { x = 0, y = 0 };
                var ptDst = new POINT { x = x, y = y };
                var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = AC_SRC_ALPHA };
                UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
            }
            catch { }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    // Nhan duong gui nho ngay duoi dao chinh (xuyen chuot, tu doi theo WiFi / Tailscale)
    class RoutePillForm : Form
    {
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        public RoutePillForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Enabled = false;
        }

        public void ShowRoute(RouteKind rk, Point anchorCenter, int anchorBaseSize, bool topMost)
        {
            string text = RouteHelper.LabelOf(rk);
            if (text.Length == 0) { if (Visible) Hide(); return; }
            TopMost = topMost;
            int w = rk == RouteKind.Tailscale ? 92 : 68;
            int h = 22;
            var wa = Screen.FromPoint(anchorCenter).WorkingArea;
            int x = anchorCenter.X - w / 2;
            int y = anchorCenter.Y + (int)Math.Round(anchorBaseSize * 0.44);
            if (y + h > wa.Bottom - 2) y = wa.Bottom - h - 2;
            if (y < wa.Top + 4) y = wa.Top + 4;
            if (x + w > wa.Right - 4) x = wa.Right - w - 4;
            if (x < wa.Left + 4) x = wa.Left + 4;

            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    RectangleF dr;
                    RouteHelper.DrawRoutePill(g, w * 0.5f, 1f, rk, 1.0f, 8.2f, 20, out dr);
                }
                if (!Visible) Show();
                Win32.PushBitmap(Handle, bmp, x, y);
                SetBounds(x, y, w, h, BoundsSpecified.All);
            }
        }
    }

    // Nhan trang thai bo tron, nen toi mo, chu trang ro, khong cat mep
    class StatusPillForm : Form
    {
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        public StatusPillForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        public void ShowStatus(string text, ConnState state, Point anchorCenter, int anchorBaseSize, bool topMost, bool isHint = false)
        {
            TopMost = topMost;
            using (var font = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var tmp = new Bitmap(1, 1))
            using (var tg = Graphics.FromImage(tmp))
            {
                tg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                SizeF sz = tg.MeasureString(text, font);
                int h = 30;
                int iconD = 16;
                int padL = 9, gap = 7, padR = 13;
                int w = Math.Max(140, (int)Math.Ceiling(padL + iconD + gap + sz.Width + padR));

                var wa = Screen.FromPoint(anchorCenter).WorkingArea;
                int x = anchorCenter.X - w / 2;
                int y = (anchorCenter.Y - anchorBaseSize / 2) - h - 10;
                if (y < wa.Top + 8) y = (anchorCenter.Y + anchorBaseSize / 2) + 10;
                if (x + w > wa.Right - 8) x = wa.Right - w - 8;
                if (x < wa.Left + 8) x = wa.Left + 8;
                if (y + h > wa.Bottom - 8) y = wa.Bottom - h - 8;
                if (y < wa.Top + 8) y = wa.Top + 8;

                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.PixelOffsetMode = PixelOffsetMode.Half;

                        float rad = h - 2;
                        using (var gp = RoundedRect(new RectangleF(1f, 1f, w - 2f, h - 2f), rad * 0.5f))
                        using (var bg = new SolidBrush(Color.FromArgb(228, 15, 23, 42)))
                        using (var border = new Pen(isHint
                            ? Color.FromArgb(165, 125, 211, 252)
                            : (state == ConnState.Offline
                                ? Color.FromArgb(145, 248, 113, 113)
                                : Color.FromArgb(145, 250, 204, 21)), 1.2f))
                        {
                            g.FillPath(bg, gp);
                            g.DrawPath(border, gp);
                        }

                        // Bieu tuong canh bao nho ben trai
                        float ix = padL, iy = (h - iconD) / 2f;
                        if (isHint)
                        {
                            using (var f = new SolidBrush(Color.FromArgb(56, 189, 248)))
                            using (var bf = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                            using (var br = new SolidBrush(Color.FromArgb(15, 23, 42)))
                            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            {
                                g.FillEllipse(f, ix, iy, iconD, iconD);
                                g.DrawString("i", bf, br, new RectangleF(ix, iy + 0.5f, iconD, iconD), fmt);
                            }
                        }
                        else if (state == ConnState.Offline)
                        {
                            using (var f = new SolidBrush(Color.FromArgb(239, 68, 68)))
                            using (var xp = new Pen(Color.White, 1.8f))
                            {
                                xp.StartCap = LineCap.Round; xp.EndCap = LineCap.Round;
                                g.FillEllipse(f, ix, iy, iconD, iconD);
                                float p = 4.6f;
                                g.DrawLine(xp, ix + p, iy + p, ix + iconD - p, iy + iconD - p);
                                g.DrawLine(xp, ix + iconD - p, iy + p, ix + p, iy + iconD - p);
                            }
                        }
                        else
                        {
                            using (var f = new SolidBrush(Color.FromArgb(245, 158, 11)))
                            using (var bf = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                            using (var br = new SolidBrush(Color.FromArgb(15, 23, 42)))
                            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            {
                                g.FillEllipse(f, ix, iy, iconD, iconD);
                                g.DrawString("!", bf, br, new RectangleF(ix, iy + 0.5f, iconD, iconD), fmt);
                            }
                        }

                        using (var wb = new SolidBrush(Color.White))
                        using (var fmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                            g.DrawString(text, font, wb, new RectangleF(padL + iconD + gap, 0, w - (padL + iconD + gap + 6), h), fmt);
                    }
                    if (!Visible) Show();
                    Win32.PushBitmap(Handle, bmp, x, y);
                    SetBounds(x, y, w, h, BoundsSpecified.All);
                }
            }
        }

        static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // Ve 8 hanh tinh chi tiet bang code (supersampling 3x -> downsample bicubic), co dinh theo machineId
    internal static class PlanetRenderer
    {
        public static readonly string[] Names = new string[] {
            "Earth", "Mars", "Saturn", "Jupiter", "Neptune", "Venus", "Uranus", "Mercury"
        };

        public static readonly Color[] DotColors = new Color[] {
            Color.FromArgb(56, 148, 252),   // Earth
            Color.FromArgb(218, 92, 54),    // Mars
            Color.FromArgb(232, 200, 128),  // Saturn
            Color.FromArgb(210, 142, 92),   // Jupiter
            Color.FromArgb(52, 118, 248),   // Neptune
            Color.FromArgb(236, 198, 122),  // Venus
            Color.FromArgb(118, 218, 228),  // Uranus
            Color.FromArgb(164, 172, 184)   // Mercury
        };

        public static int PlanetIndexForId(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;
            unchecked
            {
                uint h = 2166136261u;
                for (int i = 0; i < id.Length; i++) { h ^= (uint)id[i]; h *= 16777619u; }
                return (int)(h % (uint)Names.Length);
            }
        }

        public static void DrawPlanet(Graphics target, float cx, float cy, float diameter, int planetIdx, ConnState state)
        {
            planetIdx = ((planetIdx % Names.Length) + Names.Length) % Names.Length;
            bool hasRing = (planetIdx == 2 || planetIdx == 6);
            int padW = (int)Math.Ceiling(diameter * (hasRing ? 0.62f : 0.24f));
            int padH = (int)Math.Ceiling(diameter * 0.24f);
            int bw = Math.Max(16, (int)Math.Ceiling(diameter) + padW * 2);
            int bh = Math.Max(16, (int)Math.Ceiling(diameter) + padH * 2);

            const int SS = 3; // supersampling 3x, giu dung ti le 1:1 cho hanh tinh co vanh
            float scale = Math.Min((float)SS, 360f / Math.Max(bw, bh));
            int sw = Math.Max(16, (int)Math.Round(bw * scale));
            int sh = Math.Max(16, (int)Math.Round(bh * scale));

            using (var hi = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb))
            using (var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb))
            {
                using (var hg = Graphics.FromImage(hi))
                {
                    hg.Clear(Color.Transparent);
                    hg.SmoothingMode = SmoothingMode.HighQuality;
                    hg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    hg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    DrawPlanetRaw(hg, sw * 0.5f, sh * 0.5f, diameter * 0.5f * scale, planetIdx);
                }
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(hi, new RectangleF(0, 0, bw, bh), new RectangleF(0, 0, sw, sh), GraphicsUnit.Pixel);
                }

                float dx = cx - bw * 0.5f;
                float dy = cy - bh * 0.5f;
                if (state == ConnState.Offline)
                {
                    float dim = 0.80f;
                    var cm = new ColorMatrix(new float[][] {
                        new float[] { 0.299f * dim, 0.299f * dim, 0.299f * dim, 0, 0 },
                        new float[] { 0.587f * dim, 0.587f * dim, 0.587f * dim, 0, 0 },
                        new float[] { 0.114f * dim, 0.114f * dim, 0.114f * dim, 0, 0 },
                        new float[] { 0, 0, 0, 0.96f, 0 },
                        new float[] { 0, 0, 0, 0, 1 }
                    });
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        target.DrawImage(bmp,
                            new PointF[] { new PointF(dx, dy), new PointF(dx + bw, dy), new PointF(dx, dy + bh) },
                            new RectangleF(0, 0, bw, bh), GraphicsUnit.Pixel, ia);
                    }
                }
                else if (state == ConnState.Unstable)
                {
                    float sat = 0.72f, dim = 0.94f;
                    float sr = (1 - sat) * 0.299f * dim, sg = (1 - sat) * 0.587f * dim, sb = (1 - sat) * 0.114f * dim;
                    var cm = new ColorMatrix(new float[][] {
                        new float[] { sr + sat * dim, sr, sr, 0, 0 },
                        new float[] { sg, sg + sat * dim, sg, 0, 0 },
                        new float[] { sb, sb, sb + sat * dim, 0, 0 },
                        new float[] { 0, 0, 0, 0.98f, 0 },
                        new float[] { 0, 0, 0, 0, 1 }
                    });
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        target.DrawImage(bmp,
                            new PointF[] { new PointF(dx, dy), new PointF(dx + bw, dy), new PointF(dx, dy + bh) },
                            new RectangleF(0, 0, bw, bh), GraphicsUnit.Pixel, ia);
                    }
                }
                else
                {
                    target.DrawImage(bmp, dx, dy, bw, bh);
                }
            }
        }

        static void DrawPlanetRaw(Graphics g, float cx, float cy, float r, int idx)
        {
            Color glowCol = DotColors[idx];
            // Hao quang khi quyen mem quanh hanh tinh
            using (var gp = new GraphicsPath())
            {
                float gr = r * (idx == 2 ? 1.18f : 1.24f);
                gp.AddEllipse(cx - gr, cy - gr, gr * 2f, gr * 2f);
                using (var pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterColor = Color.FromArgb(130, glowCol.R, glowCol.G, glowCol.B);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, glowCol.R, glowCol.G, glowCol.B) };
                    g.FillEllipse(pgb, cx - gr, cy - gr, gr * 2f, gr * 2f);
                }
            }

            // Vanh sau (Sao Tho voi ranh Cassini / Sao Thien Vuong nghieng doc)
            if (idx == 2) DrawSaturnRingHalf(g, cx, cy, r * 0.86f, true);
            else if (idx == 6) DrawUranusRingHalf(g, cx, cy, r * 0.95f, true);

            float pr = (idx == 2) ? r * 0.82f : r;
            var bodyRect = new RectangleF(cx - pr, cy - pr, pr * 2f, pr * 2f);
            var st = g.Save();
            using (var clip = new GraphicsPath())
            {
                clip.AddEllipse(bodyRect);
                g.SetClip(clip, CombineMode.Intersect);

                switch (idx)
                {
                    case 0: DrawEarth(g, cx, cy, pr); break;
                    case 1: DrawMars(g, cx, cy, pr); break;
                    case 2: DrawSaturnBody(g, cx, cy, pr); break;
                    case 3: DrawJupiter(g, cx, cy, pr); break;
                    case 4: DrawNeptune(g, cx, cy, pr); break;
                    case 5: DrawVenus(g, cx, cy, pr); break;
                    case 6: DrawUranusBody(g, cx, cy, pr); break;
                    default: DrawMercury(g, cx, cy, pr); break;
                }

                // Do bong hinh cau 3D sac net: sang tren-trai, bong toi sau duoi-phai (phu kin 100%)
                using (var sp = new GraphicsPath())
                {
                    float sr = pr * 2.45f;
                    float lx = cx - pr * 0.42f;
                    float ly = cy - pr * 0.42f;
                    sp.AddEllipse(lx - sr, ly - sr, sr * 2f, sr * 2f);
                    using (var pgb = new PathGradientBrush(sp))
                    {
                        pgb.CenterPoint = new PointF(lx, ly);
                        pgb.InterpolationColors = new ColorBlend
                        {
                            Colors = new Color[] {
                                Color.FromArgb(228, 3, 6, 16),
                                Color.FromArgb(165, 5, 10, 26),
                                Color.FromArgb(52, 6, 14, 34),
                                Color.FromArgb(0, 255, 255, 255),
                                Color.FromArgb(72, 255, 252, 240)
                            },
                            Positions = new float[] { 0f, 0.28f, 0.48f, 0.68f, 1f }
                        };
                        g.FillEllipse(pgb, lx - sr, ly - sr, sr * 2f, sr * 2f);
                    }
                }

                // Diem phan quang tren-trai (specular sheen mem)
                using (var hp = new GraphicsPath())
                {
                    float hx = cx - pr * 0.36f, hy = cy - pr * 0.38f, hr = pr * 0.34f;
                    hp.AddEllipse(hx - hr, hy - hr, hr * 2f, hr * 2f);
                    using (var pgb = new PathGradientBrush(hp))
                    {
                        pgb.CenterColor = Color.FromArgb(idx == 0 ? 78 : 54, 255, 255, 255);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        g.FillEllipse(pgb, hx - hr, hy - hr, hr * 2f, hr * 2f);
                    }
                }

                // Vien sang phan chieu khi quyen (Fresnel rim light) o ria ngoai
                using (var rimIn = new Pen(Color.FromArgb(idx == 0 ? 185 : 135,
                    Math.Min(255, glowCol.R + 95), Math.Min(255, glowCol.G + 95), Math.Min(255, glowCol.B + 95)), pr * 0.11f))
                    g.DrawEllipse(rimIn, cx - pr + pr * 0.03f, cy - pr + pr * 0.03f, pr * 2f - pr * 0.06f, pr * 2f - pr * 0.06f);
            }
            g.Restore(st);

            // Cung vien sang mong phia chieu sang
            using (var rimCrisp = new Pen(Color.FromArgb(205, Math.Min(255, glowCol.R + 115), Math.Min(255, glowCol.G + 115), Math.Min(255, glowCol.B + 115)), Math.Max(1.2f, pr * 0.032f)))
                g.DrawArc(rimCrisp, bodyRect, 145f, 165f);

            // Vanh truoc (vong qua truoc mat cau)
            if (idx == 2) DrawSaturnRingHalf(g, cx, cy, r * 0.86f, false);
            else if (idx == 6) DrawUranusRingHalf(g, cx, cy, r * 0.95f, false);
        }

        static void DrawSaturnRingHalf(Graphics g, float cx, float cy, float r, bool backHalf)
        {
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(-20f);
            float startDeg = backHalf ? 180f : 0f;
            float rxA = r * 1.72f, ryA = r * 0.44f;   // Vanh A ngoai
            float rxB = r * 1.40f, ryB = r * 0.36f;   // Vanh B day sang (cach A boi ranh Cassini)
            float rxC = r * 1.15f, ryC = r * 0.30f;   // Vanh C trong mo
            using (var pA = new Pen(Color.FromArgb(backHalf ? 185 : 228, 212, 184, 132), r * 0.16f))
            using (var pCassini = new Pen(Color.FromArgb(backHalf ? 90 : 120, 48, 38, 28), r * 0.055f))
            using (var pB = new Pen(Color.FromArgb(backHalf ? 215 : 250, 244, 218, 162), r * 0.22f))
            using (var pC = new Pen(Color.FromArgb(backHalf ? 95 : 125, 166, 138, 98), r * 0.11f))
            {
                g.DrawArc(pA, -rxA, -ryA, rxA * 2f, ryA * 2f, startDeg, 180f);
                g.DrawArc(pCassini, -r * 1.56f, -r * 0.40f, r * 3.12f, r * 0.80f, startDeg, 180f);
                g.DrawArc(pB, -rxB, -ryB, rxB * 2f, ryB * 2f, startDeg, 180f);
                g.DrawArc(pC, -rxC, -ryC, rxC * 2f, ryC * 2f, startDeg, 180f);
            }
            g.Restore(st);
        }

        static void DrawUranusRingHalf(Graphics g, float cx, float cy, float r, bool backHalf)
        {
            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(72f);
            float startDeg = backHalf ? 180f : 0f;
            float rx = r * 1.52f, ry = r * 0.34f;
            using (var p1 = new Pen(Color.FromArgb(backHalf ? 140 : 210, 198, 246, 255), Math.Max(1.8f, r * 0.07f)))
            using (var p2 = new Pen(Color.FromArgb(backHalf ? 80 : 125, 132, 214, 232), Math.Max(1.2f, r * 0.04f)))
            {
                g.DrawArc(p1, -rx, -ry, rx * 2f, ry * 2f, startDeg, 180f);
                g.DrawArc(p2, -rx * 0.87f, -ry * 0.87f, rx * 1.74f, ry * 1.74f, startDeg, 180f);
            }
            g.Restore(st);
        }

        static void DrawCrater(Graphics g, float cx, float cy, float cr, Color floorCol, Color shadowCol, Color rimCol)
        {
            // Bong do tren-trai trong mieng ho + vien sang duoi-phai tao do sau 3D that
            using (var rim = new Pen(rimCol, Math.Max(1.1f, cr * 0.24f)))
                g.DrawEllipse(rim, cx - cr, cy - cr, cr * 2f, cr * 2f);
            using (var fl = new SolidBrush(floorCol))
                g.FillEllipse(fl, cx - cr * 0.88f, cy - cr * 0.88f, cr * 1.76f, cr * 1.76f);
            using (var sh = new Pen(shadowCol, Math.Max(1.3f, cr * 0.30f)))
                g.DrawArc(sh, cx - cr * 0.78f, cy - cr * 0.78f, cr * 1.56f, cr * 1.56f, 165f, 145f);
            using (var lit = new Pen(Color.FromArgb(145, 255, 244, 230), Math.Max(0.9f, cr * 0.16f)))
                g.DrawArc(lit, cx - cr * 0.96f, cy - cr * 0.96f, cr * 1.92f, cr * 1.92f, -20f, 125f);
        }

        static void DrawEarth(Graphics g, float cx, float cy, float r)
        {
            // Dai duong xanh cobalt sau den xanh ngoc
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(38, 134, 244), Color.FromArgb(8, 38, 138), 52f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);

            // Luc dia co vien bien ngoc (shelf), rung xanh tham, cao nguyen va sa mac vang
            using (var shelf = new Pen(Color.FromArgb(110, 48, 206, 224), r * 0.09f))
            using (var forest = new SolidBrush(Color.FromArgb(46, 148, 74)))
            using (var meadow = new SolidBrush(Color.FromArgb(98, 178, 86)))
            using (var desert = new SolidBrush(Color.FromArgb(204, 182, 114)))
            using (var pNA = new GraphicsPath())
            using (var pSA = new GraphicsPath())
            using (var pEA = new GraphicsPath())
            {
                pNA.AddClosedCurve(new PointF[] {
                    new PointF(cx - r * 0.92f, cy - r * 0.56f),
                    new PointF(cx - r * 0.56f, cy - r * 0.80f),
                    new PointF(cx - r * 0.14f, cy - r * 0.58f),
                    new PointF(cx - r * 0.22f, cy - r * 0.30f),
                    new PointF(cx - r * 0.44f, cy - r * 0.12f),
                    new PointF(cx - r * 0.72f, cy - r * 0.24f)
                }, 0.55f);
                g.DrawPath(shelf, pNA); g.FillPath(forest, pNA);

                pSA.AddClosedCurve(new PointF[] {
                    new PointF(cx - r * 0.40f, cy - r * 0.04f),
                    new PointF(cx - r * 0.10f, cy + r * 0.06f),
                    new PointF(cx - r * 0.08f, cy + r * 0.34f),
                    new PointF(cx - r * 0.30f, cy + r * 0.68f),
                    new PointF(cx - r * 0.46f, cy + r * 0.36f)
                }, 0.52f);
                g.DrawPath(shelf, pSA); g.FillPath(meadow, pSA);

                pEA.AddClosedCurve(new PointF[] {
                    new PointF(cx + r * 0.14f, cy - r * 0.62f),
                    new PointF(cx + r * 0.70f, cy - r * 0.64f),
                    new PointF(cx + r * 0.94f, cy - r * 0.20f),
                    new PointF(cx + r * 0.72f, cy + r * 0.10f),
                    new PointF(cx + r * 0.56f, cy + r * 0.48f),
                    new PointF(cx + r * 0.24f, cy + r * 0.50f),
                    new PointF(cx + r * 0.12f, cy + r * 0.02f)
                }, 0.48f);
                g.DrawPath(shelf, pEA); g.FillPath(forest, pEA);
                g.FillEllipse(desert, cx + r * 0.20f, cy - r * 0.16f, r * 0.48f, r * 0.26f);
                g.FillEllipse(meadow, cx + r * 0.42f, cy - r * 0.46f, r * 0.34f, r * 0.24f);
            }

            // Hai chom bang cuc
            using (var ice = new SolidBrush(Color.FromArgb(228, 240, 250, 255)))
            {
                g.FillEllipse(ice, cx - r * 0.52f, cy - r * 1.12f, r * 1.04f, r * 0.34f);
                g.FillEllipse(ice, cx - r * 0.44f, cy + r * 0.80f, r * 0.88f, r * 0.30f);
            }

            // Dai may trang mong uon luon
            using (var c1 = new Pen(Color.FromArgb(195, 255, 255, 255), r * 0.11f))
            using (var c2 = new Pen(Color.FromArgb(155, 242, 248, 255), r * 0.08f))
            {
                c1.StartCap = LineCap.Round; c1.EndCap = LineCap.Round;
                c2.StartCap = LineCap.Round; c2.EndCap = LineCap.Round;
                g.DrawBezier(c1, cx - r * 0.92f, cy - r * 0.18f, cx - r * 0.42f, cy - r * 0.34f, cx + r * 0.02f, cy - r * 0.02f, cx + r * 0.48f, cy - r * 0.26f);
                g.DrawBezier(c2, cx - r * 0.68f, cy + r * 0.30f, cx - r * 0.18f, cy + r * 0.16f, cx + r * 0.24f, cy + r * 0.44f, cx + r * 0.82f, cy + r * 0.22f);
                g.DrawBezier(c2, cx - r * 0.18f, cy - r * 0.62f, cx + r * 0.20f, cy - r * 0.72f, cx + r * 0.56f, cy - r * 0.54f, cx + r * 0.88f, cy - r * 0.60f);
            }
        }

        static void DrawMars(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(242, 134, 76), Color.FromArgb(132, 40, 22), 50f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);

            // Vung cao nguyen sang & thung lung bazan sam (Valles Marineris / Syrtis)
            using (var dark = new SolidBrush(Color.FromArgb(138, 102, 28, 16)))
            using (var dust = new SolidBrush(Color.FromArgb(105, 248, 174, 114)))
            {
                g.FillEllipse(dark, cx - r * 0.76f, cy - r * 0.18f, r * 0.90f, r * 0.44f);
                g.FillEllipse(dark, cx + r * 0.10f, cy + r * 0.18f, r * 0.72f, r * 0.42f);
                g.FillEllipse(dust, cx - r * 0.46f, cy - r * 0.68f, r * 0.76f, r * 0.34f);
            }
            using (var canyon = new Pen(Color.FromArgb(145, 78, 20, 12), r * 0.085f))
            {
                canyon.StartCap = LineCap.Round; canyon.EndCap = LineCap.Round;
                g.DrawBezier(canyon, cx - r * 0.48f, cy + r * 0.10f, cx - r * 0.12f, cy + r * 0.22f, cx + r * 0.22f, cy + r * 0.06f, cx + r * 0.52f, cy + r * 0.16f);
            }

            // Mieng ho va cham 3D ro net o co ve tinh that!
            Color floorC = Color.FromArgb(175, 136, 48, 28);
            Color shadC = Color.FromArgb(190, 74, 20, 12);
            Color rimC = Color.FromArgb(130, 248, 178, 126);
            DrawCrater(g, cx - r * 0.34f, cy - r * 0.30f, r * 0.21f, floorC, shadC, rimC);
            DrawCrater(g, cx + r * 0.26f, cy - r * 0.18f, r * 0.16f, floorC, shadC, rimC);
            DrawCrater(g, cx - r * 0.06f, cy + r * 0.38f, r * 0.18f, floorC, shadC, rimC);
            DrawCrater(g, cx + r * 0.42f, cy + r * 0.28f, r * 0.11f, floorC, shadC, rimC);
            DrawCrater(g, cx - r * 0.56f, cy + r * 0.22f, r * 0.10f, floorC, shadC, rimC);

            // Chom bang cuc Bac & Nam
            using (var ice = new SolidBrush(Color.FromArgb(228, 250, 246, 244)))
            {
                g.FillEllipse(ice, cx - r * 0.40f, cy - r * 1.08f, r * 0.80f, r * 0.30f);
                g.FillEllipse(ice, cx - r * 0.28f, cy + r * 0.86f, r * 0.56f, r * 0.22f);
            }
        }

        static void DrawSaturnBody(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(248, 224, 158), Color.FromArgb(168, 126, 72), 82f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            var st = g.Save();
            g.TranslateTransform(cx, cy); g.RotateTransform(-20f);
            Color[] bands = {
                Color.FromArgb(135, 168, 134, 86), Color.FromArgb(150, 252, 232, 178),
                Color.FromArgb(155, 196, 152, 92), Color.FromArgb(140, 236, 206, 144),
                Color.FromArgb(145, 178, 136, 78), Color.FromArgb(130, 228, 196, 136),
                Color.FromArgb(145, 142, 108, 66)
            };
            float[] ys = { -0.84f, -0.58f, -0.32f, -0.06f, 0.20f, 0.46f, 0.70f };
            for (int i = 0; i < bands.Length; i++)
                using (var b = new SolidBrush(bands[i])) g.FillRectangle(b, -r * 1.4f, ys[i] * r, r * 2.8f, r * 0.22f);
            // Bong mo cua vanh chieu len phia tren hanh tinh
            using (var rShadow = new Pen(Color.FromArgb(95, 58, 42, 24), r * 0.14f))
                g.DrawArc(rShadow, -r * 1.2f, -r * 0.62f, r * 2.4f, r * 0.56f, 10f, 160f);
            g.Restore(st);
        }

        static void DrawJupiter(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(242, 214, 176), Color.FromArgb(158, 102, 64), 86f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            var st = g.Save();
            g.TranslateTransform(cx, cy); g.RotateTransform(-7f);
            Color[] bands = {
                Color.FromArgb(185, 136, 98, 74),  Color.FromArgb(195, 242, 218, 184),
                Color.FromArgb(215, 186, 108, 66), Color.FromArgb(195, 248, 228, 198),
                Color.FromArgb(220, 172, 92, 56),  Color.FromArgb(185, 232, 198, 158),
                Color.FromArgb(190, 146, 96, 66),  Color.FromArgb(170, 218, 186, 152)
            };
            float[] ys = { -0.96f, -0.68f, -0.40f, -0.14f, 0.14f, 0.40f, 0.64f, 0.84f };
            float[] hs = { 0.28f, 0.28f, 0.26f, 0.28f, 0.26f, 0.24f, 0.22f, 0.22f };
            for (int i = 0; i < bands.Length; i++)
                using (var b = new SolidBrush(bands[i])) g.FillRectangle(b, -r * 1.4f, ys[i] * r, r * 2.8f, hs[i] * r);

            // Goi may xoan nhe tren cac van khi
            using (var wisp = new Pen(Color.FromArgb(135, 255, 244, 224), r * 0.05f))
            {
                wisp.StartCap = LineCap.Round; wisp.EndCap = LineCap.Round;
                g.DrawBezier(wisp, -r * 0.9f, -r * 0.28f, -r * 0.35f, -r * 0.18f, r * 0.15f, -r * 0.34f, r * 0.85f, -r * 0.22f);
                g.DrawBezier(wisp, -r * 0.85f, r * 0.04f, -r * 0.2f, r * 0.12f, r * 0.25f, -r * 0.04f, r * 0.9f, r * 0.06f);
            }

            // Vet Do Lon (Great Red Spot) sac net voi vien kem & loi xoan
            float sx = r * 0.02f, sy = r * 0.17f, sw = r * 0.62f, sh = r * 0.34f;
            using (var halo = new Pen(Color.FromArgb(175, 248, 228, 198), r * 0.06f))
            using (var outer = new SolidBrush(Color.FromArgb(245, 186, 62, 38)))
            using (var inner = new SolidBrush(Color.FromArgb(235, 228, 108, 66)))
            using (var eye = new SolidBrush(Color.FromArgb(215, 246, 168, 118)))
            {
                g.DrawEllipse(halo, sx, sy, sw, sh);
                g.FillEllipse(outer, sx, sy, sw, sh);
                g.FillEllipse(inner, sx + sw * 0.14f, sy + sh * 0.16f, sw * 0.72f, sh * 0.68f);
                g.FillEllipse(eye, sx + sw * 0.30f, sy + sh * 0.30f, sw * 0.40f, sh * 0.40f);
            }
            g.Restore(st);
        }

        static void DrawNeptune(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(52, 134, 255), Color.FromArgb(16, 36, 138), 52f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            using (var band = new SolidBrush(Color.FromArgb(135, 98, 186, 255)))
            using (var darkSpot = new SolidBrush(Color.FromArgb(175, 12, 26, 98)))
            using (var cirrus = new Pen(Color.FromArgb(185, 206, 242, 255), r * 0.065f))
            {
                cirrus.StartCap = LineCap.Round; cirrus.EndCap = LineCap.Round;
                g.FillRectangle(band, cx - r * 1.3f, cy - r * 0.40f, r * 2.6f, r * 0.18f);
                g.FillRectangle(band, cx - r * 1.3f, cy + r * 0.20f, r * 2.6f, r * 0.16f);
                g.FillEllipse(darkSpot, cx - r * 0.48f, cy - r * 0.08f, r * 0.64f, r * 0.30f);
                g.DrawBezier(cirrus, cx - r * 0.68f, cy - r * 0.18f, cx - r * 0.22f, cy - r * 0.28f, cx + r * 0.24f, cy - r * 0.14f, cx + r * 0.72f, cy - r * 0.24f);
                g.DrawBezier(cirrus, cx - r * 0.22f, cy + r * 0.42f, cx + r * 0.16f, cy + r * 0.34f, cx + r * 0.42f, cy + r * 0.46f, cx + r * 0.68f, cy + r * 0.38f);
            }
        }

        static void DrawVenus(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(254, 230, 168), Color.FromArgb(188, 124, 56), 58f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            var st = g.Save();
            g.TranslateTransform(cx, cy); g.RotateTransform(14f);
            using (var p1 = new Pen(Color.FromArgb(155, 255, 246, 214), r * 0.24f))
            using (var p2 = new Pen(Color.FromArgb(128, 198, 134, 62), r * 0.20f))
            {
                p1.StartCap = LineCap.Round; p1.EndCap = LineCap.Round;
                p2.StartCap = LineCap.Round; p2.EndCap = LineCap.Round;
                g.DrawBezier(p1, -r * 1.1f, -r * 0.48f, -r * 0.35f, -r * 0.72f, r * 0.35f, -r * 0.28f, r * 1.1f, -r * 0.52f);
                g.DrawBezier(p2, -r * 1.1f, -r * 0.04f, -r * 0.30f, r * 0.16f, r * 0.30f, -r * 0.22f, r * 1.1f, r * 0.02f);
                g.DrawBezier(p1, -r * 1.1f, r * 0.40f, -r * 0.35f, r * 0.22f, r * 0.35f, r * 0.62f, r * 1.1f, r * 0.36f);
            }
            g.Restore(st);
        }

        static void DrawUranusBody(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(176, 244, 248), Color.FromArgb(58, 152, 184), 50f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            using (var hood = new SolidBrush(Color.FromArgb(115, 224, 252, 255)))
            using (var band = new SolidBrush(Color.FromArgb(85, 86, 186, 206)))
            {
                g.FillEllipse(hood, cx - r * 0.64f, cy - r * 0.92f, r * 1.28f, r * 0.66f);
                g.FillRectangle(band, cx - r * 1.2f, cy + r * 0.06f, r * 2.4f, r * 0.22f);
            }
        }

        static void DrawMercury(Graphics g, float cx, float cy, float r)
        {
            using (var bg = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2, r * 2),
                Color.FromArgb(204, 210, 218), Color.FromArgb(92, 98, 108), 50f))
                g.FillEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            // Tia phat xa tu ho va cham lon
            using (var ray = new Pen(Color.FromArgb(85, 238, 242, 248), r * 0.032f))
            {
                for (int i = 0; i < 6; i++)
                {
                    double a = i * Math.PI / 3.0 + 0.3;
                    g.DrawLine(ray, cx - r * 0.14f, cy + r * 0.22f, cx - r * 0.14f + (float)Math.Cos(a) * r * 0.64f, cy + r * 0.22f + (float)Math.Sin(a) * r * 0.64f);
                }
            }
            Color floorC = Color.FromArgb(155, 118, 124, 134);
            Color shadC = Color.FromArgb(185, 58, 62, 72);
            Color rimC = Color.FromArgb(145, 232, 236, 244);
            DrawCrater(g, cx - r * 0.38f, cy - r * 0.32f, r * 0.24f, floorC, shadC, rimC);
            DrawCrater(g, cx + r * 0.26f, cy - r * 0.22f, r * 0.18f, floorC, shadC, rimC);
            DrawCrater(g, cx - r * 0.14f, cy + r * 0.22f, r * 0.26f, floorC, shadC, rimC);
            DrawCrater(g, cx + r * 0.38f, cy + r * 0.28f, r * 0.14f, floorC, shadC, rimC);
            DrawCrater(g, cx + r * 0.02f, cy - r * 0.56f, r * 0.11f, floorC, shadC, rimC);
            DrawCrater(g, cx - r * 0.56f, cy + r * 0.30f, r * 0.12f, floorC, shadC, rimC);
        }
    }

    // Tao anh loc xoay (sieu bao nhin tu quy dao) hoan toan bang code: 6-octave domain-warped fBM + noi khoi 3D
    internal static class StormRenderer
    {
        static float Hash2(int ix, int iy)
        {
            unchecked
            {
                uint h = (uint)(ix * 374761393 + iy * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFFFFu) / (float)0x1000000;
            }
        }

        static float ValueNoise(float x, float y)
        {
            int ix = (int)Math.Floor(x);
            int iy = (int)Math.Floor(y);
            float fx = x - ix, fy = y - iy;
            float ux = fx * fx * (3f - 2f * fx);
            float uy = fy * fy * (3f - 2f * fy);
            float a = Hash2(ix, iy);
            float b = Hash2(ix + 1, iy);
            float c = Hash2(ix, iy + 1);
            float d = Hash2(ix + 1, iy + 1);
            return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
        }

        static float Fbm(float x, float y, int octaves)
        {
            float sum = 0f, amp = 0.52f, freq = 1f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * ValueNoise(x * freq, y * freq);
                norm += amp;
                freq *= 2.07f;
                amp *= 0.51f;
            }
            return sum / norm;
        }

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - e0) / (e1 - e0)));
            return t * t * (3f - 2f * t);
        }

        static float CloudHeight(float nx, float ny, out float eyeMask, out float eyeWall, out float nDetail)
        {
            float r = (float)Math.Sqrt(nx * nx + ny * ny);
            float ang = (float)Math.Atan2(ny, nx);
            // Xoan oc logarithm manh hon de cuon sau vao tam
            float swirl = ang + 5.6f * (float)Math.Log(r + 0.125f);
            float sx = (float)Math.Cos(swirl) * r * 3.8f + 9.1f;
            float sy = (float)Math.Sin(swirl) * r * 3.8f + 4.7f;

            // 2-stage domain warp cho cac dai may cuon nhap nho tu nhien nhu anh ve tinh
            float qx = Fbm(sx + 1.3f, sy + 2.7f, 4);
            float qy = Fbm(sx + 5.8f, sy + 1.1f, 4);
            float f = Fbm(sx + 1.65f * qx, sy + 1.65f * qy, 5);
            nDetail = Fbm(nx * 9.5f - qy * 2.1f + 3.4f, ny * 9.5f + qx * 2.1f + 7.2f, 3);

            // 4 nhanh xoan chinh ro net + 2 nhanh phu cuon day tao chieu sau & do tuong phan cao
            float armMain = 0.5f + 0.5f * (float)Math.Sin(swirl * 4.0f + (qx - 0.5f) * 3.4f);
            float armSub = 0.5f + 0.5f * (float)Math.Sin(swirl * 2.0f - r * 4.8f + (qy - 0.5f) * 2.8f);
            float arms = (float)Math.Pow(armMain, 1.55) * 0.72f + (float)Math.Pow(armSub, 1.45) * 0.28f;

            // Mat bao sau toi (r < 0.13) + thanh mat dung cao sang ruc (r ~ 0.19)
            eyeMask = SmoothStep(0.095f, 0.175f, r);
            eyeWall = (float)Math.Exp(-Math.Pow((r - 0.195f) / 0.068f, 2.0));

            float h = Math.Max(0f, Math.Min(1.2f, arms * 0.68f + f * 0.54f + nDetail * 0.20f - 0.24f));
            h = Math.Max(h, eyeWall * (0.86f + 0.22f * nDetail));
            return h * eyeMask;
        }

        public static Bitmap GenerateProceduralStorm(int size = 512)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                float[] heights = new float[size * size];
                float[] eyes = new float[size * size];
                float[] walls = new float[size * size];
                float[] details = new float[size * size];
                float half = size * 0.5f;
                float invHalf = 1f / half;

                for (int y = 0; y < size; y++)
                {
                    float ny = (y + 0.5f - half) * invHalf;
                    int row = y * size;
                    for (int x = 0; x < size; x++)
                    {
                        float nx = (x + 0.5f - half) * invHalf;
                        float r = (float)Math.Sqrt(nx * nx + ny * ny);
                        if (r >= 0.995f) continue;
                        float em, ew, nd;
                        heights[row + x] = CloudHeight(nx, ny, out em, out ew, out nd);
                        eyes[row + x] = em;
                        walls[row + x] = ew;
                        details[row + x] = nd;
                    }
                }

                byte[] buf = new byte[data.Stride * size];
                // Huong anh sang cheo tren-trai tao khoi may 3D noi bat
                const float lx = -0.66f, ly = -0.66f;
                for (int y = 0; y < size; y++)
                {
                    float ny = (y + 0.5f - half) * invHalf;
                    int row = y * size;
                    int rowOff = y * data.Stride;
                    for (int x = 0; x < size; x++)
                    {
                        float nx = (x + 0.5f - half) * invHalf;
                        float r = (float)Math.Sqrt(nx * nx + ny * ny);
                        if (r >= 0.995f) continue;

                        int idx = row + x;
                        float h = heights[idx];
                        float eyeMask = eyes[idx];
                        float eyeWall = walls[idx];
                        float nd = details[idx];

                        // Tinh gradient chieu cao dam may -> anh sang khoi 3D
                        float hx = (x + 1 < size ? heights[idx + 1] : h) - (x > 0 ? heights[idx - 1] : h);
                        float hy = (y + 1 < size ? heights[idx + size] : h) - (y > 0 ? heights[idx - size] : h);
                        float relief = Math.Max(-0.35f, Math.Min(0.45f, (hx * lx + hy * ly) * 9.5f));

                        float outerFade = 1f - SmoothStep(0.50f, 0.985f, r + (nd - 0.5f) * 0.24f);
                        float eyeDarkFill = 1f - SmoothStep(0.10f, 0.19f, r);
                        float alpha = Math.Max(eyeDarkFill * 0.98f, Math.Min(1f, outerFade * (0.24f + 0.94f * h)));
                        if (r > 0.84f) alpha *= (1f - SmoothStep(0.84f, 0.992f, r));
                        alpha = Math.Max(0f, Math.Min(1f, alpha));
                        if (alpha <= 0.002f) continue;

                        // Do tuong phan sang-toi manh: khe may xanh den tham -> dinh may trang xam ngoc trai
                        float lit = Math.Max(0f, Math.Min(1f, h * 0.84f + eyeWall * 0.36f + relief * 0.55f - 0.06f));
                        lit = (float)Math.Pow(lit, 0.92);

                        float cr, cg, cb;
                        if (lit < 0.38f)
                        {
                            float k = lit / 0.38f;
                            cr = 10f + (40f - 10f) * k;
                            cg = 18f + (64f - 18f) * k;
                            cb = 36f + (104f - 36f) * k;
                        }
                        else if (lit < 0.72f)
                        {
                            float k = (lit - 0.38f) / 0.34f;
                            cr = 40f + (152f - 40f) * k;
                            cg = 64f + (178f - 64f) * k;
                            cb = 104f + (212f - 104f) * k;
                        }
                        else
                        {
                            float k = (lit - 0.72f) / 0.28f;
                            cr = 152f + (248f - 152f) * k;
                            cg = 178f + (252f - 178f) * k;
                            cb = 212f + (255f - 212f) * k;
                        }

                        // Vien xam xanh sac sau ben trong mat bao (tuyet doi khong nhat nhoa)
                        float eyeBevel = eyeDarkFill * 0.96f;
                        cr = cr * (1f - eyeBevel) + 5f * eyeBevel;
                        cg = cg * (1f - eyeBevel) + 9f * eyeBevel;
                        cb = cb * (1f - eyeBevel) + 19f * eyeBevel;

                        int a = (int)Math.Round(alpha * 255f);
                        int pr = (int)Math.Round(Math.Max(0f, Math.Min(255f, cr)) * alpha);
                        int pg = (int)Math.Round(Math.Max(0f, Math.Min(255f, cg)) * alpha);
                        int pb = (int)Math.Round(Math.Max(0f, Math.Min(255f, cb)) * alpha);
                        int off = rowOff + x * 4;
                        buf[off] = (byte)pb;
                        buf[off + 1] = (byte)pg;
                        buf[off + 2] = (byte)pr;
                        buf[off + 3] = (byte)a;
                    }
                }
                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }
    }

    // Dao ve tinh chon may khi co tu 3 may tro len (nhan phia tren, icon hanh tinh)
    enum SatTransferMode { None, Swirl, Progress, Done, Error }

    class SatelliteForm : Form
    {
        public const int LABEL_H = 21;
        public const int LABEL_GAP = 3;
        public const int ROUTE_GAP = 3;
        public const int ROUTE_H = 18;
        public const int ROUTE_SLOT = ROUTE_GAP + ROUTE_H;
        public const int PAD_TOP = 2;
        public const int PAD_BOTTOM = 4;
        public const int PAD_SIDE = 22;
        public const int MOTION_PAD = 0;

        public string PeerId = "";
        public string DisplayName = "";
        public int PlanetIndex = 0;
        public ConnState State = ConnState.Online;
        public RouteKind Route = RouteKind.Unknown;
        public bool IsOverflow = false;
        public bool IsHighlighted = false;
        public bool IsDimmed = false;
        public SatTransferMode TransferMode = SatTransferMode.None;
        public double SwirlT = 0.0;
        public int TransferPct = 0;
        public Point Center;
        public Point IslandCenter;
        public Point PlanetScreenCenter;
        public Rectangle ActualBounds;
        public int BaseD = 114;
        public int HoverD = 138;

        // Trang thai hoat anh giang co ho den (khong dong bo giua cac ve tinh)
        public double TugPhase = 0.0;
        public double TugCycleSec = 3.1;
        public double TugMaxPullPx = 22.0;
        public double TugPull = 0.0; // 0..1 hut vao tam, <0 giat thoat vuot ra ngoai
        readonly Random tugRng = new Random(Guid.NewGuid().GetHashCode());
        readonly Action<SatelliteForm, string[]> onDropFiles;
        readonly Action<SatelliteForm> onHoverChange;
        readonly Action<SatelliteForm> onClick;

        public static Rectangle BoundsForCenter(Point center, int d)
        {
            int w = d + PAD_SIDE * 2;
            int h = PAD_TOP + LABEL_H + LABEL_GAP + d + PAD_BOTTOM;
            int x = center.X - w / 2;
            int y = center.Y - (PAD_TOP + LABEL_H + LABEL_GAP + d / 2);
            return new Rectangle(x, y, w, h);
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        public SatelliteForm(Action<SatelliteForm, string[]> onDropFiles, Action<SatelliteForm> onHoverChange, Action<SatelliteForm> onClick)
        {
            this.onDropFiles = onDropFiles;
            this.onHoverChange = onHoverChange;
            this.onClick = onClick;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            AllowDrop = true;
            StartPosition = FormStartPosition.Manual;

            DragEnter += (s, e) => {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.None; return; }
                e.Effect = DragDropEffects.Copy;
                if (!IsHighlighted) { IsHighlighted = true; PaintSatellite(); if (onHoverChange != null) onHoverChange(this); }
            };
            DragOver += (s, e) => {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragLeave += (s, e) => {
                if (IsHighlighted) { IsHighlighted = false; PaintSatellite(); if (onHoverChange != null) onHoverChange(this); }
            };
            DragDrop += (s, e) => {
                IsHighlighted = false;
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0 && onDropFiles != null) onDropFiles(this, files);
            };
            MouseClick += (s, e) => { if (e.Button == MouseButtons.Left && onClick != null) onClick(this); };
        }

        public void ShowAt(Point center, Point islandCenter, string peerId, string name, int planetIdx, ConnState st, bool isOverflow, bool topMost, double initialPhase = -1.0, RouteKind route = RouteKind.Unknown)
        {
            Center = center;
            IslandCenter = islandCenter;
            PeerId = peerId;
            DisplayName = name;
            PlanetIndex = planetIdx;
            State = st;
            Route = route;
            IsOverflow = isOverflow;
            IsHighlighted = false;
            IsDimmed = false;
            TransferMode = SatTransferMode.None;
            SwirlT = 0.0;
            TransferPct = 0;
            BaseD = 114;
            HoverD = 138;
            int seedHash = (peerId ?? name ?? "").GetHashCode();
            TugCycleSec = 2.25 + ((Math.Abs(seedHash) % 190) / 100.0);
            TugMaxPullPx = 0.0;
            TugPhase = initialPhase >= 0.0 ? initialPhase : ((Math.Abs(seedHash / 13) % 100) / 100.0);
            TugPull = 0.0;
            TopMost = topMost;
            if (!Visible) Show();
            PaintSatellite();
        }

        public static double ComputeTugPull(double phase)
        {
            // 0.00..0.72: hut troi dan vao tam (tang toc mem mu 1.65)
            // 0.72..0.85: giat thoat ra ngoai vuot qua vi tri goc (-0.34)
            // 0.85..1.00: lang nhe ve vi tri goc
            if (phase < 0.72)
                return Math.Pow(phase / 0.72, 1.65);
            if (phase < 0.85)
            {
                double u = (phase - 0.72) / 0.13;
                double ease = 1.0 - Math.Pow(1.0 - u, 3.0);
                return 1.0 - 1.34 * ease; // 1.0 -> -0.34
            }
            double w = (phase - 0.85) / 0.15;
            return -0.34 * (1.0 - w * w); // -0.34 -> 0.0
        }

        public void StepTug(double dt)
        {
            // Tat ca cac kieu hinh (anh that, bao loc, ho den ve code) deu dung yen tron nguyen
            if (Math.Abs(TugPull) > 0.001) { TugPull = 0.0; PaintSatellite(); }
        }

        public void PaintSatellite()
        {
            if (IsDisposed || !IsHandleCreated) return;
            bool focusBig = IsHighlighted || TransferMode != SatTransferMode.None;
            int d = focusBig ? HoverD : BaseD;
            int mPad = 0;
            int coreW = d + PAD_SIDE * 2;
            int coreH = PAD_TOP + LABEL_H + LABEL_GAP + d + ROUTE_SLOT + PAD_BOTTOM;
            int w = coreW + mPad * 2;
            int h = coreH + mPad * 2;
            int homeLeft = Center.X - coreW / 2;
            int homeTop = Center.Y - (PAD_TOP + LABEL_H + LABEL_GAP + d / 2);
            var wa = Screen.FromPoint(Center).WorkingArea;
            if (homeLeft < wa.Left + 2) homeLeft = wa.Left + 2;
            if (homeLeft + coreW > wa.Right - 2) homeLeft = wa.Right - coreW - 2;
            if (homeTop < wa.Top + 2) homeTop = wa.Top + 2;
            if (homeTop + coreH > wa.Bottom - 2) homeTop = wa.Bottom - coreH - 2;
            int x = homeLeft - mPad;
            int y = homeTop - mPad;

            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.PixelOffsetMode = PixelOffsetMode.Half;

                    float cx = mPad + coreW / 2f;
                    float cy = mPad + PAD_TOP + LABEL_H + LABEL_GAP + d / 2f;
                    float r = d / 2f - 4f;
                    float dimAlpha = (IsDimmed && !focusBig) ? 0.40f : 1.0f;

                    if (IsOverflow)
                    {
                        Color f1 = IsHighlighted ? Color.FromArgb(248, 71, 85, 105) : Color.FromArgb((int)(240 * dimAlpha), 51, 65, 85);
                        Color f2 = IsHighlighted ? Color.FromArgb(248, 30, 41, 59) : Color.FromArgb((int)(240 * dimAlpha), 15, 23, 42);
                        Color rim = IsHighlighted ? Color.FromArgb(255, 255, 240, 210) : Color.FromArgb((int)(225 * dimAlpha), 148, 163, 184);
                        using (var br = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2f, r * 2f), f1, f2, 45f))
                        using (var pen = new Pen(rim, IsHighlighted ? 2.6f : 1.8f))
                        {
                            g.FillEllipse(br, cx - r, cy - r, r * 2f, r * 2f);
                            g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                        }
                        string shortNum = DisplayName.Replace(" máy", "").Replace(" more", "");
                        using (var f = new Font("Segoe UI", IsHighlighted ? 14f : 12.5f, FontStyle.Bold))
                        using (var wb = new SolidBrush(Color.FromArgb((int)(255 * dimAlpha), 255, 255, 255)))
                        using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString(shortNum, f, wb, new RectangleF(cx - r, cy - r, r * 2f, r * 2f), fmt);
                    }
                    else
                    {
                        // Ve tinh dung yen tron nguyen tai vi tri cung o tat ca cac kieu hinh
                        float px = cx;
                        float py = cy;

                        // Hieu ung vien sang khi re file len ve tinh
                        if (IsHighlighted || TransferMode == SatTransferMode.Swirl)
                        {
                            float hr = r + 3.0f;
                            Color coreCol = State == ConnState.Offline ? Color.FromArgb(245, 248, 113, 113) : Color.FromArgb(255, 255, 255, 255);
                            Color glowCol = State == ConnState.Offline ? Color.FromArgb(115, 239, 68, 68) : Color.FromArgb(120, 125, 211, 252);
                            using (var hp = new Pen(coreCol, 2.4f))
                                g.DrawEllipse(hp, px - hr, py - hr, hr * 2f, hr * 2f);
                            using (var glow = new Pen(glowCol, 4.6f))
                                g.DrawEllipse(glow, px - hr - 1f, py - hr - 1f, (hr + 1f) * 2f, (hr + 1f) * 2f);
                        }

                        PlanetRenderer.DrawPlanet(g, px, py, (d - 10f), PlanetIndex, State);

                        if (TransferMode == SatTransferMode.Swirl)
                        {
                            // File icon xoan oc thu nho vao hanh tinh dich (bo ve code cu)
                            double t = Math.Max(0.0, Math.Min(1.0, SwirlT));
                            double dist = r * 1.15 * (1.0 - t * t);
                            double ang = t * Math.PI * 3.2 - 0.8;
                            float fx = px + (float)(Math.Cos(ang) * dist);
                            float fy = py + (float)(Math.Sin(ang) * dist);
                            float fs = (float)(1.0 - 0.72 * t);
                            float fw = 16f * fs, fh = 20f * fs;
                            using (var tp = new Pen(Color.FromArgb((int)(200 * (1.0 - t * 0.5)), 250, 214, 155), 2.0f))
                            {
                                var pts = new List<PointF>();
                                for (int i = 0; i <= 10; i++)
                                {
                                    double tt = Math.Max(0.0, t - 0.25) + Math.Min(0.25, t) * (i / 10.0);
                                    double dd = r * 1.15 * (1.0 - tt * tt);
                                    double aa = tt * Math.PI * 3.2 - 0.8;
                                    pts.Add(new PointF(px + (float)(Math.Cos(aa) * dd), py + (float)(Math.Sin(aa) * dd)));
                                }
                                if (pts.Count >= 2) g.DrawLines(tp, pts.ToArray());
                            }
                            using (var fbr = new SolidBrush(Color.FromArgb((int)(245 * (1.0 - t * 0.3)), 255, 255, 255)))
                            using (var fpen = new Pen(Color.FromArgb(220, 250, 214, 155), 1.3f))
                            {
                                g.FillRectangle(fbr, fx - fw / 2f, fy - fh / 2f, fw, fh);
                                g.DrawRectangle(fpen, fx - fw / 2f, fy - fh / 2f, fw, fh);
                            }
                        }
                        else if (TransferMode == SatTransferMode.Progress)
                        {
                            float pr = r + 2.5f;
                            using (var track = new Pen(Color.FromArgb(110, 255, 255, 255), 3.4f))
                            using (var arc = new Pen(Color.FromArgb(255, 250, 214, 155), 3.4f))
                            {
                                arc.StartCap = LineCap.Round; arc.EndCap = LineCap.Round;
                                g.DrawEllipse(track, px - pr, py - pr, pr * 2f, pr * 2f);
                                g.DrawArc(arc, px - pr, py - pr, pr * 2f, pr * 2f, -90f, Math.Max(8f, 360f * Math.Max(0, Math.Min(100, TransferPct)) / 100f));
                            }
                            using (var scrim = new SolidBrush(Color.FromArgb(170, 10, 15, 28)))
                            using (var pf = new Font("Segoe UI", 9.0f, FontStyle.Bold))
                            using (var wb = new SolidBrush(Color.White))
                            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            {
                                g.FillEllipse(scrim, px - r * 0.62f, py - r * 0.62f, r * 1.24f, r * 1.24f);
                                g.DrawString(TransferPct + "%", pf, wb, new RectangleF(px - r, py - r, r * 2f, r * 2f), fmt);
                            }
                        }
                        else if (TransferMode == SatTransferMode.Done)
                        {
                            float pr = r + 2.5f;
                            using (var okPen = new Pen(Color.FromArgb(245, 34, 197, 94), 3.2f))
                                g.DrawEllipse(okPen, px - pr, py - pr, pr * 2f, pr * 2f);
                            DrawMiniBadge(g, px + r * 0.62f, py - r * 0.58f, 18f, Color.FromArgb(34, 197, 94), "✓");
                        }
                        else if (TransferMode == SatTransferMode.Error)
                        {
                            float pr = r + 2.5f;
                            using (var erPen = new Pen(Color.FromArgb(245, 239, 68, 68), 3.2f))
                                g.DrawEllipse(erPen, px - pr, py - pr, pr * 2f, pr * 2f);
                            DrawMiniBadge(g, px + r * 0.62f, py - r * 0.58f, 18f, Color.FromArgb(220, 38, 38), "×");
                        }
                        else if (State == ConnState.Unstable)
                        {
                            using (var pen = new Pen(Color.FromArgb((int)(245 * dimAlpha), 250, 204, 21), IsHighlighted ? 2.4f : 1.9f))
                            {
                                pen.DashStyle = DashStyle.Custom;
                                pen.DashPattern = new float[] { 2.4f, 1.8f };
                                g.DrawEllipse(pen, px - r - 1.5f, py - r - 1.5f, (r + 1.5f) * 2f, (r + 1.5f) * 2f);
                            }
                            DrawMiniBadge(g, px + r * 0.62f, cy + r * 0.58f, 14f, Color.FromArgb(245, 158, 11), "!");
                        }
                        else if (State == ConnState.Offline)
                        {
                            float sr = r * 0.66f;
                            using (var bgSlash = new Pen(Color.FromArgb((int)(175 * dimAlpha), 15, 23, 42), 5.2f))
                            using (var sp = new Pen(Color.FromArgb((int)(245 * dimAlpha), 239, 68, 68), 3.0f))
                            {
                                bgSlash.StartCap = LineCap.Round; bgSlash.EndCap = LineCap.Round;
                                sp.StartCap = LineCap.Round; sp.EndCap = LineCap.Round;
                                g.DrawLine(bgSlash, px - sr, py - sr, px + sr, py + sr);
                                g.DrawLine(sp, px - sr, py - sr, px + sr, py + sr);
                            }
                            DrawMiniBadge(g, px + r * 0.62f, py + r * 0.58f, 14f, Color.FromArgb(220, 38, 38), "×");
                        }
                    }

                    // Nhan ten may LUON ON DINH ngay phia tren vi tri goc, KHONG giat rung theo hanh tinh!
                    string pillText = DisplayName.Length > 16 ? (DisplayName.Substring(0, 15) + "…") : DisplayName;
                    using (var lf = new Font("Segoe UI", 9.1f, FontStyle.Bold))
                    {
                        SizeF ts = g.MeasureString(pillText, lf);
                        float pw = Math.Min(coreW - 4f, Math.Max(52f, ts.Width + 14f));
                        float lpx = cx - pw / 2f;
                        float lpy = mPad + PAD_TOP + 2f;
                        using (var path = new GraphicsPath())
                        {
                            float ph = LABEL_H, rr = ph / 2f;
                            path.AddArc(lpx, lpy, rr * 2, ph, 90, 180);
                            path.AddArc(lpx + pw - rr * 2, lpy, rr * 2, ph, 270, 180);
                            path.CloseFigure();
                            using (var bg = new SolidBrush(Color.FromArgb((int)(232 * dimAlpha), 15, 23, 42)))
                            using (var bd = new Pen(focusBig ? Color.FromArgb(225, 255, 240, 210) : Color.FromArgb((int)(110 * dimAlpha), 148, 163, 184), 1.0f))
                            using (var wb = new SolidBrush(Color.FromArgb((int)(255 * dimAlpha), 255, 255, 255)))
                            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            {
                                g.FillPath(bg, path);
                                g.DrawPath(bd, path);
                                g.DrawString(pillText, lf, wb, new RectangleF(lpx, lpy, pw, ph), fmt);
                            }
                        }
                    }

                    // Nhan duong gui nho ngay duoi ve tinh (chi hien khi con ket noi va ro duong WiFi / Tailscale)
                    if (!IsOverflow && State != ConnState.Offline && Route != RouteKind.Unknown)
                    {
                        float rpy = mPad + PAD_TOP + LABEL_H + LABEL_GAP + d + ROUTE_GAP;
                        RectangleF rdr;
                        RouteHelper.DrawRoutePill(g, cx, rpy, Route, dimAlpha, 7.6f, ROUTE_H, out rdr);
                    }
                }
                Win32.PushBitmap(Handle, bmp, x, y);
                PlanetScreenCenter = new Point(x + (int)Math.Round(mPad + coreW / 2f), y + (int)Math.Round(mPad + PAD_TOP + LABEL_H + LABEL_GAP + d / 2f));
                ActualBounds = new Rectangle(homeLeft, homeTop, coreW, coreH);
                SetBounds(x, y, w, h, BoundsSpecified.All);
            }
        }

        static void DrawMiniBadge(Graphics g, float bx, float by, float bd, Color col, string ch)
        {
            using (var f = new SolidBrush(col))
            using (var e = new Pen(Color.White, 1.3f))
            using (var fn = new Font("Segoe UI", 8.0f, FontStyle.Bold))
            using (var wb = new SolidBrush(ch == "!" ? Color.FromArgb(15, 23, 42) : Color.White))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillEllipse(f, bx - bd / 2f, by - bd / 2f, bd, bd);
                g.DrawEllipse(e, bx - bd / 2f, by - bd / 2f, bd, bd);
                g.DrawString(ch, fn, wb, new RectangleF(bx - bd / 2f, by - bd / 2f + 0.5f, bd, bd), fmt);
            }
        }
    }

    class PillForm : Form
    {
        const int IDLE_TICK_MS = 50;
        const int ACTIVE_TICK_MS = 33;
        const double SWIRL_DURATION_SEC = 0.68;
        const double BOUNCE_FAIL_DURATION_SEC = 0.65;
        const double PULSE_DURATION_SEC = 0.36;
        const double UNSTABLE_SEC = 5.0;
        const double OFFLINE_SEC = 15.0;
        const int MAX_SATELLITE_SLOTS = 5;
        const int MAX_DIRECT_PEERS_WHEN_OVERFLOW = 4;

        enum OverlayMode { Idle, Transfer, Done, Error }

        readonly Config cfg;
        readonly NotifyIcon tray;
        readonly object peerLock = new object();
        readonly Dictionary<string, PeerInfo> peersById = new Dictionary<string, PeerInfo>();        // CHI may da ghep doi
        readonly Dictionary<string, PeerInfo> pendingPeersById = new Dictionary<string, PeerInfo>(); // may la cho ghep doi
        readonly Dictionary<string, string> batchRootMap = new Dictionary<string, string>();
        readonly Dictionary<string, int> batchFileCount = new Dictionary<string, int>();
        readonly Dictionary<string, int> batchDirCount = new Dictionary<string, int>();
        readonly Dictionary<string, long> batchByteCount = new Dictionary<string, long>();
        UdpClient sharedUdp;

        readonly System.Windows.Forms.Timer renderTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer satHideTimer = new System.Windows.Forms.Timer();
        readonly Random rng = new Random();
        readonly List<OrbitSpark> sparks = new List<OrbitSpark>();
        readonly List<SatelliteForm> satForms = new List<SatelliteForm>();
        Form overflowPanel = null;
        bool satellitesShown = false;

        Bitmap stormTex, blackholeTex, canvasBmp;
        Icon appIcon;
        int canvasSize = 0;

        int baseSize, expandedSize;
        double currentSizeF;
        Point centerPt;
        int lastWinX = int.MinValue, lastWinY = int.MinValue, lastWinSz = -1;

        ConnState connState = ConnState.Online;
        double blinkPhase = 0;
        double statusFlashLeftSec = 0;
        string hintPillText = "";
        double hintPillLeftSec = 0;
        StatusPillForm statusPill = null;
        RoutePillForm routePill = null;
        string lastRoutePillKey = "";

        bool expanded = false, sending = false, hiddenFullscreen = false, hovered = false;
        bool userHidden = false;
        Point dragStart; bool dragging = false, mouseDownLeft = false, dragMoved = false;
        Point downScreen;

        // Phien ghep doi nhap ma 6 so (ECDH P-256 + chung thuc HMAC khong lo ma plain)
        readonly object pairLock = new object();
        string pairSessionId = "", pairPeerId = "", pairPeerName = "", pairPeerHost = "", pairCode = "";
        int pairPeerPort = 18793;
        int pairAttempts = 0;
        bool pairIsInitiator = false;
        ECDiffieHellmanCng pairMyEcdh = null;
        string pairMyPubB64 = "";
        string pairRemotePubB64 = "";
        byte[] pairMasterKey = null;
        Form pairDialog = null;
        Label pairStatusLbl = null;
        Label pairErrorLbl = null;
        TextBox pairCodeBox = null;
        Button pairSubmitBtn = null;
        System.Windows.Forms.Timer pairRetryTimer = null;

        // Hang doi truyen tai, theo doi job/file live & panel quan ly
        readonly object jobsLock = new object();
        readonly List<TransferJob> activeJobs = new List<TransferJob>();
        readonly Queue<TransferJob> sendQueue = new Queue<TransferJob>();
        readonly AutoResetEvent sendQueueSignal = new AutoResetEvent(false);
        readonly Dictionary<string, TransferJob> receiveJobsByBatch = new Dictionary<string, TransferJob>();
        int transferUiVersion = 0;
        int renderedTransferUiVersion = -1;
        volatile bool appClosing = false;
        Form transferPanel = null;
        System.Windows.Forms.Timer transferUiTimer = null;
        Label transferHeaderStatsLbl = null;
        readonly Dictionary<string, Label> jobStatsLabels = new Dictionary<string, Label>();
        readonly Dictionary<string, Label> itemStatusLabels = new Dictionary<string, Label>();
        readonly Dictionary<string, ProgressBar> itemProgBars = new Dictionary<string, ProgressBar>();
        readonly Dictionary<string, Label> jobProgLabels = new Dictionary<string, Label>();

        // DNS cache cho PingLoop (tranh chan loop 3s khi hostname Tailscale chet)
        readonly object dnsCacheLock = new object();
        readonly Dictionary<string, KeyValuePair<IPAddress, DateTime>> dnsCache = new Dictionary<string, KeyValuePair<IPAddress, DateTime>>();

        // Hotkey goi dao (mac dinh Ctrl x2 hoac to hop tuy chinh)
        volatile bool recordingHotkey = false;
        bool pulseActive = false;
        double pulseElapsedSec = 0;
        IntPtr kbHook = IntPtr.Zero;
        LowLevelKeyboardProc kbProc;
        bool ctrlIsDown = false, altIsDown = false, shiftIsDown = false;
        bool otherKeyPressed = false;
        long lastComboFireMs = 0;
        readonly List<long> ctrlTapTimesMs = new List<long>();
        DateTime lastPartCleanupUtc = DateTime.MinValue;
        delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string lpModuleName);

        float angleDeg = 0f;
        long lastTickMs;
        double lightningCooldownSec = 2.4, lightningLeftSec = 0, lightningDurationSec = 0.20;
        float lightningAngleRad = 0.5f, lightningRadiusFrac = 0.45f;
        float lightningAngle2Rad = 1.2f, lightningRadius2Frac = 0.40f;
        bool lightningHasSecond = false;

        bool swirlActive = false;
        double swirlElapsedSec = 0;
        PeerInfo pendingSendPeer = null;
        string[] pendingSendPaths = null;

        bool bounceFailActive = false;
        double bounceFailElapsedSec = 0;

        OverlayMode overlayMode = OverlayMode.Idle;
        string transferDir = "";
        int transferPct = 0, transferIndex = 1, transferTotal = 1;
        double transferSpeedBps = 0.0, transferEtaSec = -1.0;
        int activeReceives = 0;
        double statusLeftSec = 0;

        readonly List<Notif> notifs = new List<Notif>();
        readonly object notifLock = new object();
        int unread = 0;
        Form notifPanel = null;
        Notif expandedNotif = null;

        ToolStripMenuItem pillTopItem, trayTopItem;
        ToolStripMenuItem pillHideItem, trayHideItem;
        ToolStripMenuItem trayNotifItem, trayTransferItem, trayFolderItem, traySettingsItem, trayAutoItem, trayExitItem;
        ToolStripMenuItem pillLockItem, pillSettingsItem, pillExitItem;
        ToolStripMenuItem pairingMenu;
        readonly HashSet<ToolStripDropDown> hookedDropDowns = new HashSet<ToolStripDropDown>();

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= Win32.WS_EX_LAYERED; return cp; }
        }

        static string LogPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dropisland.log"); } }

        static int EvenSize(double v) { return Math.Max(48, (int)Math.Round(v / 2.0) * 2); }
        static string FormatBytes(long b)
        {
            if (b >= 1024L * 1024L * 1024L) return (b / (1024.0 * 1024.0 * 1024.0)).ToString("0.00") + " GB";
            if (b >= 1024 * 1024) return (b / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            if (b >= 1024) return (b / 1024) + " KB";
            return b + " B";
        }
        static string FormatSpeed(double bps)
        {
            if (bps <= 1.0) return "";
            if (bps >= 1024.0 * 1024.0) return (bps / (1024.0 * 1024.0)).ToString("0.0") + " MB/s";
            if (bps >= 1024.0) return (bps / 1024.0).ToString("0") + " KB/s";
            return Math.Round(bps) + " B/s";
        }
        static string FormatEta(double sec)
        {
            if (sec < 0 || double.IsNaN(sec) || double.IsInfinity(sec)) return "";
            int s = (int)Math.Ceiling(sec);
            if (s < 60) return "0:" + s.ToString("00");
            int m = s / 60;
            if (m < 60) return m + ":" + (s % 60).ToString("00");
            return (m / 60) + "h" + (m % 60).ToString("00") + "m";
        }
        void PlayNotifSound(bool isError)
        {
            if (!cfg.SoundEnabled) return;
            try
            {
                if (isError) SystemSounds.Exclamation.Play();
                else SystemSounds.Asterisk.Play();
            }
            catch { }
        }
        byte[] GetPeerKey(string peerId)
        {
            if (string.IsNullOrEmpty(peerId)) return null;
            string b64;
            if (cfg.PeerKeys.TryGetValue(peerId, out b64) && !string.IsNullOrEmpty(b64))
            {
                try
                {
                    byte[] k = Convert.FromBase64String(b64);
                    if (k.Length == 32) return k;
                }
                catch { }
            }
            return null;
        }
        bool HasPeerKey(string peerId)
        {
            return GetPeerKey(peerId) != null;
        }
        static string FormatSummary(IList<string> names)
        {
            if (names == null || names.Count == 0) return L.T("(unknown item)", "(không rõ mục)");
            if (names.Count == 1) return names[0];
            return names[0] + L.T(" and " + (names.Count - 1) + " more", " và " + (names.Count - 1) + " mục khác");
        }

        Point ClampCenter(Point desired, int sz)
        {
            var wa = Screen.FromPoint(desired).WorkingArea;
            return new Point(
                Math.Max(wa.Left + sz / 2, Math.Min(wa.Right - sz / 2, desired.X)),
                Math.Max(wa.Top + sz / 2, Math.Min(wa.Bottom - sz / 2, desired.Y)));
        }

        static readonly object logLock = new object();
        static void Log(string msg)
        {
            try {
                lock (logLock) {
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " +
                        (msg ?? "").Replace("\r", " ").Replace("\n", " ") + "\r\n";
                    File.AppendAllText(LogPath, line, Encoding.UTF8);
                }
            } catch { }
        }

        public PillForm(Config cfg)
        {
            this.cfg = cfg;
            L.Current = Config.NormalizeLanguage(cfg.Language);
            LoadNotifs();
            Directory.CreateDirectory(cfg.ReceiveDir);
            LoadAssets();
            InitSparks();
            SeedPeersFromConfig();

            baseSize = EvenSize(Config.ScaleToBaseSize(cfg.Scale));
            expandedSize = EvenSize(Config.ScaleToExpandedSize(cfg.Scale));
            currentSizeF = baseSize;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = cfg.AlwaysOnTop;
            if (appIcon != null) Icon = appIcon;
            BackColor = Color.Black;
            AllowDrop = true;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(1, 1);
            Size = new Size(baseSize, baseSize);

            var wa = Screen.PrimaryScreen.WorkingArea;
            if (cfg.X < 0) centerPt = new Point(wa.Left + wa.Width / 2, Math.Max(baseSize / 2, cfg.Y + baseSize / 2));
            else
            {
                int oldBase = cfg.SavedBaseSize > 0 ? cfg.SavedBaseSize : Config.LegacyBaseSizeForScale(cfg.HasScaleKey, cfg.Scale);
                centerPt = new Point(cfg.X + oldBase / 2, cfg.Y + oldBase / 2);
            }
            centerPt = ClampCenter(centerPt, baseSize);
            int initX = centerPt.X - baseSize / 2, initY = centerPt.Y - baseSize / 2;
            Location = new Point(initX, initY);

            tray = new NotifyIcon { Icon = appIcon ?? SystemIcons.Application, Text = "DropIsland - " + cfg.Name, Visible = true };
            var trayMenu = new ContextMenuStrip();
            trayNotifItem = new ToolStripMenuItem(L.T("Notifications", "Mở danh sách thông báo"), null, (s, e) => ToggleNotifPanel());
            trayTransferItem = new ToolStripMenuItem(L.T("Transfers", "Mở danh sách truyền file"), null, (s, e) => ToggleTransferPanel());
            trayFolderItem = new ToolStripMenuItem(L.T("Open receive folder", "Mở thư mục nhận"), null, (s, e) => OpenFolder(cfg.ReceiveDir));
            traySettingsItem = new ToolStripMenuItem(L.T("⚙ Settings...", "⚙ Cài đặt..."), null, (s, e) => ShowSettingsDialog());
            trayHideItem = new ToolStripMenuItem(L.T("Hide island", "Ẩn đảo"), null, (s, e) => ToggleHideIsland());
            trayTopItem = new ToolStripMenuItem(L.T("Always on top", "Ghim luôn trên cùng"), null, (s, e) => SetAlwaysOnTop(!cfg.AlwaysOnTop)) { Checked = cfg.AlwaysOnTop };
            trayAutoItem = new ToolStripMenuItem(L.T("Start with Windows", "Khởi động cùng Windows"), null, (s, e) =>
            {
                bool on = !IsAutostart(); SetAutostart(on); ((ToolStripMenuItem)s).Checked = on;
            }) { Checked = IsAutostart() };
            trayExitItem = new ToolStripMenuItem(L.T("Exit", "Thoát"), null, (s, e) => { tray.Visible = false; Application.Exit(); });
            trayMenu.Items.AddRange(new ToolStripItem[] {
                trayNotifItem, trayTransferItem, trayFolderItem, traySettingsItem,
                trayHideItem, trayTopItem, trayAutoItem, trayExitItem
            });
            trayMenu.Opening += (s, e) => {
                if (trayHideItem != null) trayHideItem.Text = userHidden ? L.T("Show island", "Hiện đảo") : L.T("Hide island", "Ẩn đảo");
                if (trayTopItem != null) trayTopItem.Checked = TopMost;
                trayAutoItem.Checked = IsAutostart();
                HookSmartSubmenus(trayMenu);
            };
            trayMenu.Opened += (s, e) => ClampRootMenu(trayMenu);
            HookSmartSubmenus(trayMenu);
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) { Log("click tray icon, mo/dong danh sach thong bao"); ToggleNotifPanel(); } };

            var pillMenu = new ContextMenuStrip();
            pillHideItem = new ToolStripMenuItem(L.T("Hide island", "Ẩn đảo"), null, (s, e) => ToggleHideIsland());
            pillTopItem = new ToolStripMenuItem(L.T("Always on top", "Luôn trên cùng (always on top)"), null, (s, e) => SetAlwaysOnTop(!cfg.AlwaysOnTop))
            { Checked = cfg.AlwaysOnTop, CheckOnClick = false };
            pillLockItem = new ToolStripMenuItem(L.T("Lock position", "Cố định vị trí"), null, (s, e) =>
            {
                cfg.Locked = !cfg.Locked; cfg.Save(); ((ToolStripMenuItem)s).Checked = cfg.Locked;
            }) { Checked = cfg.Locked, CheckOnClick = false };

            pairingMenu = new ToolStripMenuItem(L.T("Pairing", "Ghép đôi (Pairing)"));
            pillSettingsItem = new ToolStripMenuItem(L.T("⚙ Settings...", "⚙ Cài đặt..."), null, (s, e) => ShowSettingsDialog());
            pillExitItem = new ToolStripMenuItem(L.T("Exit DropIsland", "Tắt hẳn phần mềm"), null, (s, e) => { tray.Visible = false; Application.Exit(); });

            pillMenu.Items.AddRange(new ToolStripItem[] {
                pillHideItem, pillTopItem, pillLockItem,
                new ToolStripSeparator(),
                pairingMenu,
                pillSettingsItem,
                new ToolStripSeparator(),
                pillExitItem
            });
            pillMenu.Opening += (s, e) => {
                if (pillHideItem != null) pillHideItem.Text = userHidden ? L.T("Show island", "Hiện đảo") : L.T("Hide island", "Ẩn đảo");
                if (pillTopItem != null) pillTopItem.Checked = TopMost;
                RebuildPeerMenus();
                HookSmartSubmenus(pillMenu);
            };
            pillMenu.Opened += (s, e) => ClampRootMenu(pillMenu);
            HookSmartSubmenus(pillMenu);
            ContextMenuStrip = pillMenu;

            MouseDown += OnMouseDown; MouseMove += OnMouseMove; MouseUp += OnMouseUp;
            MouseEnter += (s, e) => { hovered = true; UpdateStatusPill(); RenderFrame(); };
            MouseLeave += (s, e) => { hovered = false; UpdateStatusPill(); RenderFrame(); };
            DragEnter += OnDragEnter; DragOver += OnDragOver;
            DragLeave += (s, e) => { Collapse(); ScheduleHideSatellites(); };
            DragDrop += OnFormDragDrop;

            satHideTimer.Interval = 260;
            satHideTimer.Tick += (s, e) => CheckHideSatellites();

            lastTickMs = Environment.TickCount;
            renderTimer.Interval = IDLE_TICK_MS;
            renderTimer.Tick += OnRenderTick;

            poll.Interval = 500;
            poll.Tick += (s, e) => {
                PollFullscreen();
                UpdateConnState();
                if ((DateTime.UtcNow - lastPartCleanupUtc).TotalMinutes >= 60.0)
                {
                    lastPartCleanupUtc = DateTime.UtcNow;
                    int expH = cfg.KeepPartForResume ? cfg.PartExpireHours : 0;
                    string rDir = cfg.ReceiveDir;
                    new Thread(() => { int r = Net.CleanupExpiredParts(rDir, expH); if (r > 0) Log("tu don .part het han: " + r); }) { IsBackground = true }.Start();
                }
            };
            poll.Start();

            Shown += (s, e) => {
                InstallKeyboardHook();
                UpdateConnState();
                RenderFrame();
                renderTimer.Start();
            };
            FormClosed += (s, e) => {
                appClosing = true;
                try { sendQueueSignal.Set(); } catch { }
                renderTimer.Stop(); poll.Stop(); satHideTimer.Stop();
                if (transferUiTimer != null) { transferUiTimer.Stop(); transferUiTimer.Dispose(); transferUiTimer = null; }
                lock (pairLock) { if (pairMyEcdh != null) { try { pairMyEcdh.Dispose(); } catch { } pairMyEcdh = null; } }
                if (kbHook != IntPtr.Zero) { UnhookWindowsHookEx(kbHook); kbHook = IntPtr.Zero; }
                HideSatellites();
                try { if (sharedUdp != null) { sharedUdp.Close(); sharedUdp = null; } } catch { }
                if (transferPanel != null) { transferPanel.Dispose(); transferPanel = null; }
                if (statusPill != null) { statusPill.Dispose(); statusPill = null; }
                if (routePill != null) { routePill.Dispose(); routePill = null; }
                if (canvasBmp != null) { canvasBmp.Dispose(); canvasBmp = null; }
                if (stormTex != null) { stormTex.Dispose(); stormTex = null; }
                if (blackholeTex != null) { blackholeTex.Dispose(); blackholeTex = null; }
                if (appIcon != null) { appIcon.Dispose(); appIcon = null; }
            };

            try
            {
                sharedUdp = new UdpClient(cfg.Port + 1);
                sharedUdp.EnableBroadcast = true;
            }
            catch (Exception ex) { Log("loi mo UDP " + (cfg.Port + 1) + ": " + ex.Message); }

            lastPartCleanupUtc = DateTime.UtcNow;
            new Thread(() => { int r = Net.CleanupExpiredParts(cfg.ReceiveDir, cfg.KeepPartForResume ? cfg.PartExpireHours : 0); if (r > 0) Log("don .part khi khoi dong: " + r); }) { IsBackground = true }.Start();
            new Thread(ReceiveLoop) { IsBackground = true }.Start();
            new Thread(DiscoveryLoop) { IsBackground = true }.Start();
            new Thread(PingLoop) { IsBackground = true }.Start();
            new Thread(SendWorkerLoop) { IsBackground = true }.Start();

            Log("start v4.0 name=" + cfg.Name + " id=" + cfg.MachineId + " pid=" + System.Diagnostics.Process.GetCurrentProcess().Id +
                " exe=" + Application.ExecutablePath +
                " style=" + cfg.Style + " scale=" + cfg.Scale + " baseSize=" + baseSize +
                " idleOpacity=" + cfg.IdleOpacity +
                " alwaysOnTop=" + cfg.AlwaysOnTop +
                " hotkey=" + (cfg.HotkeyEnabled ? cfg.HotkeyCombo : "off") +
                " center=" + centerPt.X + "," + centerPt.Y +
                " rect=" + initX + "," + initY + "," + baseSize + "x" + baseSize +
                " receiveDir=" + cfg.ReceiveDir + " port=" + cfg.Port);

            try {
                Win32.ChangeWindowMessageFilterEx(Handle, 0x0049, 1, IntPtr.Zero);
                Win32.ChangeWindowMessageFilterEx(Handle, 0x0233, 1, IntPtr.Zero);
                Win32.ChangeWindowMessageFilterEx(Handle, 0x004A, 1, IntPtr.Zero);
            } catch { }
        }

        static Bitmap DownsampleBitmap(Bitmap src, int size)
        {
            if (src == null) return null;
            if (src.Width <= size && src.Height <= size) return src;
            var dst = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new RectangleF(0, 0, size, size), new RectangleF(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
            }
            src.Dispose();
            return dst;
        }

        void LoadAssets()
        {
            // Tao 512x512 chi tiet roi giam mau 256x256 pre-mip de giam manh CPU luc ranh van sac net
            stormTex = DownsampleBitmap(StormRenderer.GenerateProceduralStorm(512), 256);
            blackholeTex = DownsampleBitmap(LoadTexture("DropIsland.blackhole.png", Path.Combine("assets", "blackhole.png")), 256);
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("DropIsland.app.ico"))
                {
                    if (s != null) appIcon = new Icon(s);
                }
            }
            catch (Exception ex) { Log("loi doc icon resource: " + ex.Message); }
            if (appIcon == null)
            {
                try
                {
                    string ip = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dropisland.ico");
                    if (File.Exists(ip)) appIcon = new Icon(ip);
                }
                catch { }
            }
        }

        Bitmap LoadTexture(string resName, string fallbackFile)
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
                {
                    if (s != null) { using (var tmp = new Bitmap(s)) return new Bitmap(tmp); }
                }
            }
            catch (Exception ex) { Log("loi doc resource " + resName + ": " + ex.Message); }
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fallbackFile);
                if (File.Exists(path)) { using (var tmp = new Bitmap(path)) return new Bitmap(tmp); }
            }
            catch { }
            return null;
        }

        void InitSparks()
        {
            var palette = new Color[] {
                Color.FromArgb(255, 255, 240, 190), Color.FromArgb(255, 255, 190, 88),
                Color.FromArgb(255, 244, 114, 182), Color.FromArgb(255, 167, 139, 250),
                Color.FromArgb(255, 103, 232, 249)
            };
            var sRng = new Random(4207);
            for (int i = 0; i < 14; i++)
            {
                float r = 0.25f + (float)Math.Pow(sRng.NextDouble(), 0.85) * 0.57f;
                sparks.Add(new OrbitSpark {
                    RadiusFrac = r, AngleRad = (float)(sRng.NextDouble() * Math.PI * 2.0),
                    AngularSpeed = (float)(0.75 + 1.15 / (r + 0.16f)),
                    SizeFrac = 0.022f + (float)sRng.NextDouble() * 0.018f,
                    TailRad = 0.18f + (float)sRng.NextDouble() * 0.24f,
                    Col = r < 0.42f ? palette[sRng.Next(0, 2)] : palette[sRng.Next(2, palette.Length)]
                });
            }
        }

        void SeedPeersFromConfig()
        {
            lock (peerLock)
            {
                // Tu dong nap cac may da ghep ben trong config (paired.<id>=rawName|host|port)
                foreach (var kv in cfg.PairedPeers)
                {
                    if (cfg.RevokedIds.Contains(kv.Key)) continue;
                    string[] parts = (kv.Value ?? "").Split('|');
                    string rawName = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : kv.Key;
                    string host = parts.Length > 1 ? parts[1] : "";
                    int port = cfg.Port;
                    if (parts.Length > 2) int.TryParse(parts[2], out port);
                    peersById[kv.Key] = new PeerInfo {
                        Id = kv.Key, RawName = rawName, Host = host, Port = port > 0 ? port : cfg.Port,
                        FromConfig = true, LastSeenUtc = DateTime.MinValue
                    };
                }
                // Chuyen tu dong may cu peer.<Name>=<host> (nhu Laptop) thanh DA GHEP de khong phai ghep lai
                foreach (var kv in cfg.Peers)
                {
                    string id = "cfg:" + kv.Key;
                    if (cfg.RevokedIds.Contains(id)) continue;
                    bool alreadyMapped = false;
                    foreach (var p in peersById.Values)
                        if (p.RawName.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) { alreadyMapped = true; break; }
                    if (alreadyMapped) continue;
                    peersById[id] = new PeerInfo {
                        Id = id, RawName = kv.Key, Host = kv.Value, Port = cfg.Port,
                        FromConfig = true, LastSeenUtc = DateTime.UtcNow.AddSeconds(-1.5)
                    };
                }
            }
        }

        bool IsPeerTrustedId(string id, string rawName)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (cfg.RevokedIds.Contains(id)) return false;
            if (cfg.PairedPeers.ContainsKey(id)) return true;
            // Kiem tra chuyen tiep tu peer.<Name> cu (Laptop)
            if (!string.IsNullOrEmpty(rawName) && cfg.Peers.ContainsKey(rawName) && !cfg.RevokedIds.Contains("cfg:" + rawName))
                return true;
            return false;
        }

        bool IsSenderTrusted(string fromId, string fromName, string remoteIp)
        {
            if (!string.IsNullOrEmpty(fromId))
            {
                if (cfg.RevokedIds.Contains(fromId)) return false;
                if (cfg.PairedPeers.ContainsKey(fromId)) return true;
                // Neu tuong ung ten may cu trong config (vd Laptop) -> van tin cay
                if (!string.IsNullOrEmpty(fromName) && cfg.Peers.ContainsKey(fromName) && !cfg.RevokedIds.Contains("cfg:" + fromName))
                    return true;
                return false;
            }
            // Giao thuc cu khong gui fromId: chi tin cay neu khop ten da ghep trong PairedPeers hoac peer.<Name> cu
            if (!string.IsNullOrEmpty(fromName))
            {
                if (cfg.Peers.ContainsKey(fromName) && !cfg.RevokedIds.Contains("cfg:" + fromName)) return true;
                foreach (var kv in cfg.PairedPeers)
                {
                    if (cfg.RevokedIds.Contains(kv.Key)) continue;
                    string[] parts = (kv.Value ?? "").Split('|');
                    if (parts.Length > 0 && parts[0].Equals(fromName, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        void MarkPeerPaired(string id, string rawName, string host, int port)
        {
            cfg.RevokedIds.Remove(id);
            cfg.PairedPeers[id] = (rawName ?? id).Replace("|", " ") + "|" + (host ?? "") + "|" + port;
            cfg.Save();
            lock (peerLock)
            {
                pendingPeersById.Remove(id);
                if (!string.IsNullOrEmpty(rawName) && peersById.ContainsKey("cfg:" + rawName))
                    peersById.Remove("cfg:" + rawName);
                peersById[id] = new PeerInfo {
                    Id = id, RawName = rawName, Host = host, Port = port > 0 ? port : cfg.Port,
                    FromConfig = true, LastSeenUtc = DateTime.UtcNow
                };
            }
            Log("ghep doi thanh cong id=" + id + " name=" + rawName + " @ " + host + ":" + port);
            UpdateConnState();
        }

        void RevokePeer(PeerInfo peer)
        {
            if (peer == null) return;
            cfg.PairedPeers.Remove(peer.Id);
            cfg.PeerKeys.Remove(peer.Id);
            cfg.RevokedIds.Add(peer.Id);
            if (peer.Id.StartsWith("cfg:")) cfg.Peers.Remove(peer.Id.Substring(4));
            else if (cfg.Peers.ContainsKey(peer.RawName)) { cfg.RevokedIds.Add("cfg:" + peer.RawName); }
            cfg.Save();
            lock (peerLock)
            {
                peersById.Remove(peer.Id);
                pendingPeersById[peer.Id] = peer;
            }
            HideSatellites();
            Log("thu hoi ghep doi id=" + peer.Id + " name=" + peer.RawName);
            UpdateConnState();
            RenderFrame();
        }

        string DisplayNameOf(PeerInfo p)
        {
            if (p == null) return "Laptop";
            string alias;
            if (cfg.Aliases.TryGetValue(p.Id, out alias) && !string.IsNullOrEmpty(alias)) return alias;
            return p.RawName;
        }

        ConnState ConnStateOf(PeerInfo p)
        {
            if (p == null) return ConnState.Offline;
            if (p.LastSeenUtc == DateTime.MinValue) return ConnState.Offline;
            double age = (DateTime.UtcNow - p.LastSeenUtc).TotalSeconds;
            if (age <= UNSTABLE_SEC) return ConnState.Online;
            if (age <= OFFLINE_SEC) return ConnState.Unstable;
            return ConnState.Offline;
        }

        static int ConnPriority(ConnState s)
        {
            if (s == ConnState.Online) return 0;
            if (s == ConnState.Unstable) return 1;
            return 2;
        }

        List<PeerInfo> SnapshotPeers()
        {
            lock (peerLock)
            {
                var list = new List<PeerInfo>(peersById.Values);
                list.Sort((a, b) =>
                {
                    int pa = ConnPriority(ConnStateOf(a));
                    int pb = ConnPriority(ConnStateOf(b));
                    if (pa != pb) return pa.CompareTo(pb);
                    int nc = string.Compare(DisplayNameOf(a), DisplayNameOf(b), StringComparison.CurrentCultureIgnoreCase);
                    if (nc != 0) return nc;
                    return string.CompareOrdinal(a.Id, b.Id);
                });
                return list;
            }
        }

        ConnState AggregateConnState(List<PeerInfo> all)
        {
            if (all == null || all.Count == 0) return ConnState.Offline;
            bool anyUnstable = false;
            foreach (var p in all)
            {
                var st = ConnStateOf(p);
                if (st == ConnState.Online) return ConnState.Online;
                if (st == ConnState.Unstable) anyUnstable = true;
            }
            return anyUnstable ? ConnState.Unstable : ConnState.Offline;
        }

        void HookSmartSubmenus(ToolStripDropDown dd)
        {
            if (dd == null || dd.IsDisposed) return;
            foreach (ToolStripItem ti in dd.Items)
            {
                var mi = ti as ToolStripMenuItem;
                if (mi == null || !mi.HasDropDownItems) continue;
                var child = mi.DropDown;
                if (hookedDropDowns.Add(child))
                {
                    var capParent = dd;
                    var capChild = child;
                    child.Opened += (s, e) => {
                        PositionSubmenuSmart(capParent, capChild);
                        HookSmartSubmenus(capChild);
                    };
                }
                HookSmartSubmenus(child);
            }
        }

        static void ClampRootMenu(ToolStripDropDown root)
        {
            if (root == null || root.IsDisposed || !root.IsHandleCreated) return;
            var wa = Screen.FromRectangle(root.Bounds).WorkingArea;
            int nx = root.Left, ny = root.Top;
            if (nx + root.Width > wa.Right - 2) nx = Math.Max(wa.Left + 2, wa.Right - root.Width - 2);
            if (nx < wa.Left + 2) nx = wa.Left + 2;
            if (ny + root.Height > wa.Bottom - 2) ny = Math.Max(wa.Top + 2, wa.Bottom - root.Height - 2);
            if (ny < wa.Top + 2) ny = wa.Top + 2;
            if (nx != root.Left || ny != root.Top)
                Win32.SetWindowPos(root.Handle, IntPtr.Zero, nx, ny, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        }

        static void PositionSubmenuSmart(ToolStripDropDown parent, ToolStripDropDown child)
        {
            if (parent == null || child == null || parent.IsDisposed || child.IsDisposed || !child.IsHandleCreated) return;
            var wa = Screen.FromRectangle(parent.Bounds).WorkingArea;
            bool parentWentLeft = false;
            var pOwner = parent.OwnerItem != null ? parent.OwnerItem.Owner as ToolStripDropDown : null;
            if (pOwner != null && parent.Left < pOwner.Left) parentWentLeft = true;

            int rightX = parent.Right - 2;
            int leftX = parent.Left - child.Width + 2;
            bool wouldOverflowRight = (rightX + child.Width) > wa.Right - 4;
            bool overlapsAncestor = false;
            var candRight = new Rectangle(rightX, child.Top, child.Width, child.Height);
            var anc = pOwner;
            while (anc != null)
            {
                if (candRight.IntersectsWith(anc.Bounds)) { overlapsAncestor = true; break; }
                anc = anc.OwnerItem != null ? anc.OwnerItem.Owner as ToolStripDropDown : null;
            }
            bool openLeft = (parentWentLeft || wouldOverflowRight || overlapsAncestor) && (leftX >= wa.Left + 2);
            int nx = openLeft ? leftX : rightX;
            if (nx + child.Width > wa.Right - 2) nx = Math.Max(wa.Left + 2, wa.Right - child.Width - 2);
            if (nx < wa.Left + 2) nx = wa.Left + 2;
            int ny = child.Top;
            if (ny + child.Height > wa.Bottom - 2) ny = Math.Max(wa.Top + 2, wa.Bottom - child.Height - 2);
            if (ny < wa.Top + 2) ny = wa.Top + 2;
            Win32.SetWindowPos(child.Handle, IntPtr.Zero, nx, ny, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        }

        void ApplyLanguage()
        {
            L.Current = Config.NormalizeLanguage(cfg.Language);
            if (trayNotifItem != null) trayNotifItem.Text = L.T("Notifications", "Mở danh sách thông báo");
            if (trayTransferItem != null) trayTransferItem.Text = L.T("Transfers", "Mở danh sách truyền file");
            if (trayFolderItem != null) trayFolderItem.Text = L.T("Open receive folder", "Mở thư mục nhận");
            if (traySettingsItem != null) traySettingsItem.Text = L.T("⚙ Settings...", "⚙ Cài đặt...");
            if (trayHideItem != null) trayHideItem.Text = userHidden ? L.T("Show island", "Hiện đảo") : L.T("Hide island", "Ẩn đảo");
            if (trayTopItem != null) trayTopItem.Text = L.T("Always on top", "Ghim luôn trên cùng");
            if (trayAutoItem != null) trayAutoItem.Text = L.T("Start with Windows", "Khởi động cùng Windows");
            if (trayExitItem != null) trayExitItem.Text = L.T("Exit", "Thoát");

            if (pillHideItem != null) pillHideItem.Text = userHidden ? L.T("Show island", "Hiện đảo") : L.T("Hide island", "Ẩn đảo");
            if (pillTopItem != null) pillTopItem.Text = L.T("Always on top", "Luôn trên cùng (always on top)");
            if (pillLockItem != null) pillLockItem.Text = L.T("Lock position", "Cố định vị trí");
            if (pairingMenu != null) pairingMenu.Text = L.T("Pairing", "Ghép đôi (Pairing)");
            if (pillSettingsItem != null) pillSettingsItem.Text = L.T("⚙ Settings...", "⚙ Cài đặt...");
            if (pillExitItem != null) pillExitItem.Text = L.T("Exit DropIsland", "Tắt hẳn phần mềm");

            RebuildPeerMenus();
            if (notifPanel != null && notifPanel.Visible) BuildNotifPanel();
            if (transferPanel != null && transferPanel.Visible) BuildTransferPanel();
            UpdateStatusPill();
            RenderFrame();
        }

        void RebuildPeerMenus()
        {
            pairingMenu.DropDownItems.Clear();
            pairingMenu.DropDownItems.Add(L.T("➕ Add device manually (IP / Tailscale)...", "➕ Thêm máy thủ công (IP / Tailscale)..."), null, (s, e) => ShowAddManualPeerDialog());
            pairingMenu.DropDownItems.Add(new ToolStripSeparator());

            var list = SnapshotPeers();
            var pairedHeader = new ToolStripMenuItem(L.T("— Paired devices (" + list.Count + ") —", "— Máy đã ghép đôi (" + list.Count + ") —")) { Enabled = false };
            pairingMenu.DropDownItems.Add(pairedHeader);
            if (list.Count == 0)
            {
                pairingMenu.DropDownItems.Add(new ToolStripMenuItem(L.T("  (No paired devices yet)", "  (Chưa ghép đôi máy nào)")) { Enabled = false });
            }
            else
            {
                foreach (var p in list)
                {
                    var peer = p;
                    var st = ConnStateOf(peer);
                    string dot = st == ConnState.Online ? "● " : (st == ConnState.Unstable ? "◐ " : "○ ");
                    string planet = PlanetRenderer.Names[PlanetRenderer.PlanetIndexForId(peer.Id)];
                    bool hasKey = HasPeerKey(peer.Id);
                    string lockIcon = hasKey ? " 🔒" : "";

                    var sub = new ToolStripMenuItem(dot + DisplayNameOf(peer) + lockIcon + " [" + planet + "] (" + peer.Host + ")");
                    sub.DropDownItems.Add(L.T("Rename display name...", "Đổi tên hiển thị..."), null, (s, e) => PromptRenamePeer(peer, false));
                    if (!hasKey)
                        sub.DropDownItems.Add(L.T("Pair (6-digit code) to activate...", "Ghép đôi (mã 6 số) để kích hoạt..."), null, (s, e) => BeginInitiatePairing(peer));
                    sub.DropDownItems.Add(L.T("Revoke pairing", "Thu hồi ghép đôi"), null, (s, e) => RevokePeer(peer));
                    pairingMenu.DropDownItems.Add(sub);
                }
            }

            pairingMenu.DropDownItems.Add(new ToolStripSeparator());

            List<PeerInfo> pendList;
            lock (peerLock) pendList = new List<PeerInfo>(pendingPeersById.Values);
            pendList.Sort((a, b) => string.Compare(a.RawName, b.RawName, StringComparison.CurrentCultureIgnoreCase));
            var pendHeader = new ToolStripMenuItem(L.T("— Waiting to pair (" + pendList.Count + ") —", "— Máy chờ ghép đôi (" + pendList.Count + ") —")) { Enabled = false };
            pairingMenu.DropDownItems.Add(pendHeader);
            if (pendList.Count == 0)
            {
                pairingMenu.DropDownItems.Add(new ToolStripMenuItem(L.T("  (No unknown devices waiting)", "  (Không có máy lạ đang chờ)")) { Enabled = false });
            }
            else
            {
                foreach (var p in pendList)
                {
                    var peer = p;
                    var item = new ToolStripMenuItem("⊕ " + peer.RawName + " (" + peer.Host + ") — " + L.T("Pair (6-digit code)...", "Ghép đôi (mã 6 số)..."), null, (s, e) => BeginInitiatePairing(peer));
                    pairingMenu.DropDownItems.Add(item);
                }
            }
        }

        void PromptRenamePeer(PeerInfo peer, bool afterPairing)
        {
            if (peer == null) return;
            string prefill = afterPairing ? peer.RawName : DisplayNameOf(peer);
            using (var dlg = new Form
            {
                Text = afterPairing ? L.T("Name newly paired device", "Đặt tên máy vừa ghép đôi") : L.T("Rename device", "Đổi tên hiển thị máy"),
                Size = new Size(372, 162),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White
            })
            {
                var lbl = new Label {
                    Text = afterPairing
                        ? L.T("Paired! Default name: " + peer.RawName + " (click OK to keep or edit)", "Đã ghép đôi! Tên mặc định: " + peer.RawName + " (bấm OK để giữ hoặc sửa)")
                        : L.T("Original name: " + peer.RawName + "  (leave blank to reset)", "Tên gốc: " + peer.RawName + "  (để trống để về mặc định)"),
                    Location = new Point(14, 14), Size = new Size(334, 22), AutoEllipsis = true,
                    ForeColor = Color.FromArgb(203, 213, 225)
                };
                var tb = new TextBox { Text = prefill, Location = new Point(14, 42), Width = 328, Font = new Font("Segoe UI", 10.0f), BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(176, 80), Width = 78, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White };
                var cancel = new Button { Text = L.T("Cancel", "Hủy"), DialogResult = DialogResult.Cancel, Location = new Point(264, 80), Width = 78, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White };
                dlg.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                Log("mo cua so dat ten peer id=" + peer.Id + " prefill='" + prefill + "' afterPairing=" + afterPairing);
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    string v = tb.Text.Trim();
                    if (string.IsNullOrEmpty(v) || (afterPairing && v == peer.RawName)) cfg.Aliases.Remove(peer.Id);
                    else cfg.Aliases[peer.Id] = v;
                    cfg.Save();
                    Log("luu ten hien thi may id=" + peer.Id + " alias='" + (cfg.Aliases.ContainsKey(peer.Id) ? cfg.Aliases[peer.Id] : peer.RawName) + "'");
                }
            }
        }

        // ---- Ghep doi nhap ma 6 so (ECDH P-256 + chung thuc HMAC khong lo ma plain) ----
        IPAddress ResolveHostCached(string host, bool forceRefresh)
        {
            if (string.IsNullOrWhiteSpace(host)) return null;
            string h = host.Trim();
            IPAddress direct;
            if (IPAddress.TryParse(h, out direct)) return direct;
            lock (dnsCacheLock)
            {
                KeyValuePair<IPAddress, DateTime> cached;
                if (!forceRefresh && dnsCache.TryGetValue(h.ToLowerInvariant(), out cached))
                {
                    if ((DateTime.UtcNow - cached.Value).TotalSeconds < 30.0)
                        return cached.Key;
                }
            }
            IPAddress resolved = null;
            try
            {
                var addrs = Dns.GetHostAddresses(h);
                if (addrs != null && addrs.Length > 0)
                {
                    resolved = addrs[0];
                    for (int i = 0; i < addrs.Length; i++)
                    {
                        if (addrs[i].AddressFamily == AddressFamily.InterNetwork) { resolved = addrs[i]; break; }
                    }
                }
            }
            catch { }
            lock (dnsCacheLock)
            {
                dnsCache[h.ToLowerInvariant()] = new KeyValuePair<IPAddress, DateTime>(resolved, DateTime.UtcNow);
            }
            return resolved;
        }

        void SendPairUdp(string host, int tcpPort, string msg)
        {
            var udp = sharedUdp; if (udp == null) return;
            try
            {
                IPAddress ip = ResolveHostCached(host, false);
                if (ip == null) return;
                byte[] b = Encoding.UTF8.GetBytes(msg);
                udp.Send(b, b.Length, new IPEndPoint(ip, tcpPort + 1));
            }
            catch { }
        }

        void BeginInitiatePairing(PeerInfo peer)
        {
            if (peer == null) return;
            string sid = Guid.NewGuid().ToString("N").Substring(0, 8);
            string pubA = "";
            ECDiffieHellmanCng ecdh = null;
            try { ecdh = PairCrypto.GenerateKeyPair(out pubA); } catch (Exception ex) { Log("loi sinh khoa ECDH: " + ex.Message); }
            lock (pairLock)
            {
                if (pairMyEcdh != null) { try { pairMyEcdh.Dispose(); } catch { } }
                pairMyEcdh = ecdh; pairMyPubB64 = pubA; pairRemotePubB64 = ""; pairMasterKey = null;
                pairSessionId = sid; pairPeerId = peer.Id; pairPeerName = peer.RawName;
                pairPeerHost = peer.Host; pairPeerPort = peer.Port; pairCode = "";
                pairAttempts = 0; pairIsInitiator = true;
            }
            string safeMe = (cfg.Name ?? Environment.MachineName).Replace(" ", "_");
            string reqMsg = "DROPISLAND_PAIR_REQ " + sid + " " + cfg.MachineId + " " + safeMe + " " + cfg.Port +
                            (string.IsNullOrEmpty(pubA) ? "" : (" " + pubA));
            SendPairUdp(peer.Host, peer.Port, reqMsg);
            Log("gui yeu cau ghep doi (nhap ma, ecdh=" + (!string.IsNullOrEmpty(pubA)) + ") sid=" + sid + " to=" + peer.RawName + " (" + peer.Id + ")");

            if (pairRetryTimer == null) { pairRetryTimer = new System.Windows.Forms.Timer { Interval = 2000 }; pairRetryTimer.Tick += (s, e) => RetryPairReq(); }
            pairRetryTimer.Start();
            ShowPairingInputDialog(peer.RawName);
        }

        void RetryPairReq()
        {
            string sid, host, pubA; int port; bool active;
            lock (pairLock)
            {
                active = pairIsInitiator && !string.IsNullOrEmpty(pairSessionId);
                sid = pairSessionId; host = pairPeerHost; port = pairPeerPort; pubA = pairMyPubB64;
            }
            if (!active) { if (pairRetryTimer != null) pairRetryTimer.Stop(); return; }
            string safeMe = (cfg.Name ?? Environment.MachineName).Replace(" ", "_");
            SendPairUdp(host, port, "DROPISLAND_PAIR_REQ " + sid + " " + cfg.MachineId + " " + safeMe + " " + cfg.Port +
                (string.IsNullOrEmpty(pubA) ? "" : (" " + pubA)));
        }

        void HandleIncomingPairReq(string sid, string fromId, string fromName, int fromPort, string fromIp, string remotePubA)
        {
            if (string.IsNullOrEmpty(fromId) || fromId == cfg.MachineId) return;
            string code;
            string myPubB = "";
            int port = fromPort > 0 ? fromPort : cfg.Port;
            lock (pairLock)
            {
                if (pairSessionId == sid && !pairIsInitiator)
                {
                    // Da hien ma cho phien nay: gui lai PAIR_CHAL neu initiator retry
                    if (!string.IsNullOrEmpty(pairMyPubB64) && !string.IsNullOrEmpty(remotePubA))
                        SendPairUdp(fromIp, port, "DROPISLAND_PAIR_CHAL " + sid + " " + cfg.MachineId + " " + pairMyPubB64);
                    return;
                }
                if (pairMyEcdh != null) { try { pairMyEcdh.Dispose(); } catch { } pairMyEcdh = null; }
                pairMyPubB64 = ""; pairRemotePubB64 = remotePubA ?? ""; pairMasterKey = null;
                if (!string.IsNullOrEmpty(remotePubA))
                {
                    try { pairMyEcdh = PairCrypto.GenerateKeyPair(out myPubB); pairMyPubB64 = myPubB; }
                    catch (Exception ex) { Log("loi sinh khoa ECDH responder: " + ex.Message); }
                }
                code = new Random().Next(100000, 1000000).ToString();
                pairSessionId = sid; pairPeerId = fromId; pairPeerName = fromName;
                pairPeerHost = fromIp; pairPeerPort = port; pairCode = code;
                pairAttempts = 0; pairIsInitiator = false;
                if (pairMyEcdh != null && !string.IsNullOrEmpty(pairRemotePubB64))
                {
                    try { pairMasterKey = PairCrypto.DerivePairingMasterKey(pairMyEcdh, pairRemotePubB64, sid, code); }
                    catch (Exception ex) { Log("loi derive ECDH responder: " + ex.Message); pairMasterKey = null; }
                }
            }
            if (!string.IsNullOrEmpty(myPubB))
                SendPairUdp(fromIp, port, "DROPISLAND_PAIR_CHAL " + sid + " " + cfg.MachineId + " " + myPubB);
            Log("nhan yeu cau ghep doi (hien ma, ecdh=" + (!string.IsNullOrEmpty(myPubB)) + ") sid=" + sid + " code=" + code + " from=" + fromName + " (" + fromId + ") @" + fromIp);
            try { BeginInvoke((Action)(() => ShowPairingCodeDisplayDialog(fromName, code))); } catch { }
        }

        void HandleIncomingPairChal(string sid, string fromId, string pubB64, string fromIp)
        {
            lock (pairLock)
            {
                if (!pairIsInitiator || sid != pairSessionId || fromId != pairPeerId) return;
                pairRemotePubB64 = pubB64 ?? "";
                if (!string.IsNullOrEmpty(fromIp)) pairPeerHost = fromIp;
            }
            Log("nhan PAIR_CHAL ECDH sid=" + sid + " from=" + fromId);
        }

        void HandleIncomingPairCode(string sid, string fromId, string fromName, int fromPort, string submittedCode, string fromIp)
        {
            string expected, host; int port, attempts; bool match, tooMany;
            byte[] masterKey = null;
            lock (pairLock)
            {
                if (pairIsInitiator || sid != pairSessionId || fromId != pairPeerId || string.IsNullOrEmpty(pairCode)) return;
                expected = pairCode; host = fromIp; port = fromPort > 0 ? fromPort : pairPeerPort;
                if (!string.IsNullOrEmpty(fromName)) pairPeerName = fromName;
                if (!string.IsNullOrEmpty(fromIp)) pairPeerHost = fromIp;
                pairPeerPort = port;
                string sub = (submittedCode ?? "").Trim();
                if (sub.StartsWith("PROOF:") && pairMasterKey != null)
                {
                    string gotProof = sub.Substring(6);
                    string expProof = PairCrypto.ComputeHmacHex(pairMasterKey, "PAIR_VERIFY:" + sid + ":" + fromId);
                    match = PairCrypto.ConstantTimeEqualsHex(gotProof, expProof);
                    if (match) masterKey = pairMasterKey;
                }
                else
                {
                    match = (sub == expected);
                    if (match) masterKey = pairMasterKey;
                }
                if (!match) pairAttempts++;
                attempts = pairAttempts;
                tooMany = (!match && attempts >= 5);
            }
            string safeMe = (cfg.Name ?? Environment.MachineName).Replace(" ", "_");
            if (match)
            {
                string ackProof = masterKey != null ? (" " + PairCrypto.ComputeHmacHex(masterKey, "PAIR_ACK:" + sid + ":" + cfg.MachineId)) : "";
                SendPairUdp(host, port, "DROPISLAND_PAIR_OK " + sid + " " + cfg.MachineId + " " + safeMe + " " + cfg.Port + ackProof);
                Log("ghep doi nhap ma DUNG sid=" + sid + " from=" + fromName + " (" + fromId + ") encKey=" + (masterKey != null));
                try { BeginInvoke((Action)(() => CompletePairingSession())); } catch { }
            }
            else
            {
                string reason = tooMany ? "too_many_attempts" : "wrong_code";
                SendPairUdp(host, port, "DROPISLAND_PAIR_ERR " + sid + " " + cfg.MachineId + " " + reason);
                Log("ghep doi nhap ma SAI sid=" + sid + " from=" + fromName + " attempt=" + attempts + "/5");
                try {
                    BeginInvoke((Action)(() => {
                        if (pairStatusLbl != null && !pairStatusLbl.IsDisposed)
                        {
                            pairStatusLbl.ForeColor = Color.FromArgb(248, 113, 113);
                            pairStatusLbl.Text = tooMany
                                ? L.T("Peer entered wrong code 5 times — session cancelled.", "Máy kia nhập sai quá 5 lần — đã hủy phiên.")
                                : L.T("Peer entered wrong code (attempt " + attempts + "/5).", "Máy kia nhập sai mã (lần " + attempts + "/5).");
                        }
                        if (tooMany)
                        {
                            lock (pairLock) { pairSessionId = ""; pairMasterKey = null; }
                            if (pairDialog != null && !pairDialog.IsDisposed) { pairDialog.Close(); pairDialog = null; }
                        }
                    }));
                } catch { }
            }
        }

        void HandleIncomingPairOk(string sid, string fromId, string fromName, int fromPort, string fromIp, string ackProof)
        {
            lock (pairLock)
            {
                if (!pairIsInitiator || sid != pairSessionId || fromId != pairPeerId) return;
                if (pairMasterKey != null && !string.IsNullOrEmpty(ackProof))
                {
                    string expectedAck = PairCrypto.ComputeHmacHex(pairMasterKey, "PAIR_ACK:" + sid + ":" + fromId);
                    if (!PairCrypto.ConstantTimeEqualsHex(ackProof, expectedAck))
                    {
                        Log("PAIR_OK ackProof khong khop sid=" + sid);
                        return;
                    }
                }
                if (!string.IsNullOrEmpty(fromName)) pairPeerName = fromName;
                if (!string.IsNullOrEmpty(fromIp)) pairPeerHost = fromIp;
                if (fromPort > 0) pairPeerPort = fromPort;
            }
            Log("ghep doi nhap ma THANH CONG (nhan PAIR_OK) sid=" + sid + " from=" + fromName);
            try { BeginInvoke((Action)(() => CompletePairingSession())); } catch { }
        }

        void HandleIncomingPairErr(string sid, string fromId, string reason)
        {
            bool match;
            lock (pairLock) { match = (pairIsInitiator && sid == pairSessionId && fromId == pairPeerId); }
            if (!match) return;
            bool tooMany = reason == "too_many_attempts";
            Log("ghep doi TU CHOI sai ma sid=" + sid + " reason=" + reason);
            try {
                BeginInvoke((Action)(() => {
                    if (tooMany)
                    {
                        lock (pairLock) pairSessionId = "";
                        if (pairRetryTimer != null) pairRetryTimer.Stop();
                        if (pairErrorLbl != null && !pairErrorLbl.IsDisposed) pairErrorLbl.Text = L.T("5 wrong attempts — session cancelled.", "Nhập sai quá 5 lần — phiên đã bị hủy.");
                        if (pairSubmitBtn != null && !pairSubmitBtn.IsDisposed) pairSubmitBtn.Enabled = false;
                        return;
                    }
                    if (pairErrorLbl != null && !pairErrorLbl.IsDisposed) pairErrorLbl.Text = L.T("Incorrect pairing code! Please try again.", "Mã ghép đôi không đúng! Vui lòng nhập lại.");
                    if (pairCodeBox != null && !pairCodeBox.IsDisposed) { pairCodeBox.SelectAll(); pairCodeBox.Focus(); }
                    if (pairSubmitBtn != null && !pairSubmitBtn.IsDisposed) pairSubmitBtn.Enabled = true;
                }));
            } catch { }
        }

        void HandleIncomingPairCancel(string sid, string fromId)
        {
            bool match;
            lock (pairLock) { match = (sid == pairSessionId && fromId == pairPeerId); if (match) pairSessionId = ""; }
            if (match)
            {
                Log("ghep doi bi huy boi ben kia sid=" + sid);
                try { BeginInvoke((Action)(() => { if (pairRetryTimer != null) pairRetryTimer.Stop(); if (pairDialog != null && !pairDialog.IsDisposed) { pairDialog.Close(); pairDialog = null; } })); } catch { }
            }
        }

        void ShowPairingInputDialog(string peerName)
        {
            if (pairDialog != null && !pairDialog.IsDisposed) { pairDialog.Close(); pairDialog = null; }
            var dlg = new Form
            {
                Text = L.T("Enter Pairing Code", "Nhập mã ghép đôi"),
                Size = new Size(376, 240),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White
            };
            var lbl = new Label {
                Text = L.T("Enter the 6-digit code shown on: " + peerName, "Nhập mã 6 số đang hiển thị trên máy: " + peerName),
                Location = new Point(16, 14), Size = new Size(334, 24), ForeColor = Color.FromArgb(203, 213, 225)
            };
            var tb = new TextBox {
                Location = new Point(16, 46), Width = 328, MaxLength = 6,
                Font = new Font("Consolas", 26f, FontStyle.Bold),
                TextAlign = HorizontalAlignment.Center,
                BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.FromArgb(125, 211, 252),
                BorderStyle = BorderStyle.FixedSingle
            };
            tb.KeyPress += (s, e) => { if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };
            var errLbl = new Label {
                Text = "", Location = new Point(16, 108), Size = new Size(334, 22),
                ForeColor = Color.FromArgb(248, 113, 113), Font = new Font("Segoe UI", 9.0f, FontStyle.Bold)
            };
            var statusLbl = new Label {
                Text = L.T("Devices only pair after entering the exact 6-digit code.", "Chỉ ghép đôi khi nhập đúng 6 số từ máy bên kia."),
                Location = new Point(16, 132), Size = new Size(334, 20), ForeColor = Color.FromArgb(148, 163, 184)
            };
            var submitBtn = new Button {
                Text = L.T("Confirm Pairing", "Xác nhận ghép đôi"), Location = new Point(16, 158), Width = 208, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            var cancelBtn = new Button {
                Text = L.T("Cancel", "Hủy"), Location = new Point(234, 158), Width = 110, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(71, 85, 105), ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            submitBtn.Click += (s, e) => {
                string typed = (tb.Text ?? "").Trim();
                if (typed.Length != 6)
                {
                    errLbl.Text = L.T("Please enter all 6 digits.", "Vui lòng nhập đủ 6 chữ số.");
                    tb.Focus();
                    return;
                }
                string sid, host, remotePub; int port; ECDiffieHellmanCng myEcdh;
                string payload = typed;
                lock (pairLock) { sid = pairSessionId; host = pairPeerHost; port = pairPeerPort; remotePub = pairRemotePubB64; myEcdh = pairMyEcdh; }
                if (string.IsNullOrEmpty(sid)) return;
                if (pairRetryTimer != null) pairRetryTimer.Stop();
                errLbl.Text = "";
                if (myEcdh != null && !string.IsNullOrEmpty(remotePub))
                {
                    try
                    {
                        byte[] mk = PairCrypto.DerivePairingMasterKey(myEcdh, remotePub, sid, typed);
                        lock (pairLock) { pairMasterKey = mk; }
                        string proof = PairCrypto.ComputeHmacHex(mk, "PAIR_VERIFY:" + sid + ":" + cfg.MachineId);
                        payload = "PROOF:" + proof;
                    }
                    catch (Exception ex) { Log("loi tinh proof ECDH: " + ex.Message); }
                }
                string safeMe = (cfg.Name ?? Environment.MachineName).Replace(" ", "_");
                SendPairUdp(host, port, "DROPISLAND_PAIR_CODE " + sid + " " + cfg.MachineId + " " + safeMe + " " + cfg.Port + " " + payload);
                Log("gui ma ghep doi sid=" + sid + " ecdhProof=" + payload.StartsWith("PROOF:") + " -> " + host + ":" + (port + 1));
            };
            cancelBtn.Click += (s, e) => {
                string sid, host; int port;
                lock (pairLock) { sid = pairSessionId; host = pairPeerHost; port = pairPeerPort; pairSessionId = ""; }
                if (!string.IsNullOrEmpty(sid)) SendPairUdp(host, port, "DROPISLAND_PAIR_CANCEL " + sid + " " + cfg.MachineId);
                if (pairRetryTimer != null) pairRetryTimer.Stop();
                dlg.Close();
            };
            dlg.AcceptButton = submitBtn;
            dlg.CancelButton = cancelBtn;
            dlg.FormClosed += (s, e) => { if (pairDialog == dlg) { pairDialog = null; pairCodeBox = null; pairErrorLbl = null; pairStatusLbl = null; pairSubmitBtn = null; } };
            dlg.Controls.AddRange(new Control[] { lbl, tb, errLbl, statusLbl, submitBtn, cancelBtn });
            pairDialog = dlg; pairCodeBox = tb; pairErrorLbl = errLbl; pairStatusLbl = statusLbl; pairSubmitBtn = submitBtn;
            dlg.Show();
            tb.Focus();
        }

        void ShowPairingCodeDisplayDialog(string peerName, string code)
        {
            if (pairDialog != null && !pairDialog.IsDisposed) { pairDialog.Close(); pairDialog = null; }
            var dlg = new Form
            {
                Text = L.T("DropIsland Pairing Code", "Mã ghép đôi DropIsland"),
                Size = new Size(368, 224),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White
            };
            var lbl = new Label {
                Text = L.T("Pairing request from: " + peerName + "\nEnter this 6-digit code on the other device:", "Yêu cầu ghép đôi từ: " + peerName + "\nĐọc mã 6 số dưới đây để nhập trên máy kia:"),
                Location = new Point(16, 14), Size = new Size(328, 42), ForeColor = Color.FromArgb(203, 213, 225)
            };
            var codeLbl = new Label {
                Text = code.Substring(0, 3) + "  " + code.Substring(3, 3),
                Location = new Point(16, 62), Size = new Size(328, 56),
                Font = new Font("Consolas", 28f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.FromArgb(125, 211, 252)
            };
            var statusLbl = new Label {
                Text = L.T("Waiting for the other device to enter the code...", "Đang chờ máy kia nhập đúng mã 6 số..."),
                Location = new Point(16, 124), Size = new Size(328, 20), ForeColor = Color.FromArgb(148, 163, 184)
            };
            var cancelBtn = new Button {
                Text = L.T("Cancel", "Hủy"), Location = new Point(234, 150), Width = 110, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(71, 85, 105), ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            cancelBtn.Click += (s, e) => {
                string sid, host; int port;
                lock (pairLock) { sid = pairSessionId; host = pairPeerHost; port = pairPeerPort; pairSessionId = ""; }
                if (!string.IsNullOrEmpty(sid)) SendPairUdp(host, port, "DROPISLAND_PAIR_CANCEL " + sid + " " + cfg.MachineId);
                dlg.Close();
            };
            dlg.FormClosed += (s, e) => { if (pairDialog == dlg) { pairDialog = null; pairStatusLbl = null; } };
            dlg.Controls.AddRange(new Control[] { lbl, codeLbl, statusLbl, cancelBtn });
            pairDialog = dlg; pairStatusLbl = statusLbl;
            dlg.Show();
        }

        void CompletePairingSession()
        {
            if (pairRetryTimer != null) pairRetryTimer.Stop();
            if (pairDialog != null && !pairDialog.IsDisposed) { pairDialog.Close(); pairDialog = null; }
            string id, name, host; int port; byte[] masterKey;
            lock (pairLock)
            {
                if (string.IsNullOrEmpty(pairSessionId)) return;
                id = pairPeerId; name = pairPeerName; host = pairPeerHost; port = pairPeerPort;
                masterKey = pairMasterKey;
                pairSessionId = ""; pairCode = ""; pairAttempts = 0; pairMasterKey = null; pairRemotePubB64 = "";
                if (pairMyEcdh != null) { try { pairMyEcdh.Dispose(); } catch { } pairMyEcdh = null; }
                pairMyPubB64 = "";
            }
            if (masterKey != null)
            {
                byte[] pKey = PairCrypto.DerivePeerKey(masterKey);
                cfg.PeerKeys[id] = Convert.ToBase64String(pKey);
                Log("da luu khoa ma hoa AES-256 + HMAC cho peer id=" + id);
            }
            MarkPeerPaired(id, name, host, port);
            PeerInfo peer = null;
            lock (peerLock) peersById.TryGetValue(id, out peer);
            if (peer != null) PromptRenamePeer(peer, true);
        }

        void ShowAddManualPeerDialog()
        {
            using (var dlg = new Form
            {
                Text = L.T("Add Device Manually (IP / Tailscale)", "Thêm máy thủ công (IP / Tailscale)"),
                Size = new Size(424, 266),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White
            })
            {
                var lHost = new Label { Text = L.T("IP address or Tailscale hostname (e.g. 192.168.1.25 or host.ts.net):", "Địa chỉ IP hoặc tên Tailscale (vd: 192.168.1.25 hoặc may.ts.net):"), Location = new Point(16, 14), Size = new Size(380, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbHost = new TextBox { Location = new Point(16, 36), Width = 376, Font = new Font("Segoe UI", 10f), BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.White };

                var lPort = new Label { Text = L.T("TCP Port (default 18793):", "Cổng TCP (mặc định 18793):"), Location = new Point(16, 72), Size = new Size(176, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbPort = new TextBox { Text = cfg.Port.ToString(), Location = new Point(16, 94), Width = 120, Font = new Font("Segoe UI", 10f), BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.White };

                var lName = new Label { Text = L.T("Nickname (optional):", "Tên gợi nhớ (tùy chọn):"), Location = new Point(156, 72), Size = new Size(220, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbName = new TextBox { Location = new Point(156, 94), Width = 236, Font = new Font("Segoe UI", 10f), BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.White };

                var statusLbl = new Label { Text = L.T("Enter an address and click 'Find & Pair'.", "Nhập địa chỉ rồi bấm 'Tìm & Ghép đôi'."), Location = new Point(16, 130), Size = new Size(376, 38), ForeColor = Color.FromArgb(148, 163, 184) };

                var findBtn = new Button { Text = L.T("Find & Pair", "Tìm & Ghép đôi"), Location = new Point(16, 178), Width = 136, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
                var saveBtn = new Button { Text = L.T("Save as Pending", "Lưu chờ kết nối"), Location = new Point(160, 178), Width = 140, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Enabled = true };
                var cancelBtn = new Button { Text = L.T("Cancel", "Hủy"), Location = new Point(308, 178), Width = 84, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(71, 85, 105), ForeColor = Color.White };

                PeerInfo foundToPair = null;
                saveBtn.Click += (s, e) => {
                    string host = (tbHost.Text ?? "").Trim();
                    if (string.IsNullOrEmpty(host)) { statusLbl.ForeColor = Color.FromArgb(248, 113, 113); statusLbl.Text = L.T("Please enter an IP or hostname.", "Vui lòng nhập IP hoặc hostname."); return; }
                    int port = cfg.Port; int.TryParse((tbPort.Text ?? "").Trim(), out port); if (port <= 0) port = cfg.Port;
                    string lbl = (tbName.Text ?? "").Trim();
                    if (string.IsNullOrEmpty(lbl)) lbl = host.Replace('.', '_');
                    cfg.Peers[lbl] = host;
                    cfg.RevokedIds.Remove("cfg:" + lbl);
                    cfg.Save();
                    lock (peerLock)
                    {
                        peersById["cfg:" + lbl] = new PeerInfo { Id = "cfg:" + lbl, RawName = lbl, Host = host, Port = port, FromConfig = true, LastSeenUtc = DateTime.MinValue };
                    }
                    Log("luu may thu cong cho ket noi: " + lbl + " -> " + host + ":" + port);
                    UpdateConnState();
                    dlg.Close();
                };

                findBtn.Click += (s, e) => {
                    string host = (tbHost.Text ?? "").Trim();
                    if (string.IsNullOrEmpty(host)) { statusLbl.ForeColor = Color.FromArgb(248, 113, 113); statusLbl.Text = L.T("Please enter an IP or hostname.", "Vui lòng nhập IP hoặc hostname."); return; }
                    int port = cfg.Port; int.TryParse((tbPort.Text ?? "").Trim(), out port); if (port <= 0) port = cfg.Port;
                    findBtn.Enabled = false;
                    statusLbl.ForeColor = Color.FromArgb(125, 211, 252);
                    statusLbl.Text = L.T("Searching for ", "Đang tìm ") + host + ":" + port + "...";

                    new Thread(() => {
                        IPAddress ip = ResolveHostCached(host, true);
                        PeerInfo match = null;
                        bool alreadyPaired = false;
                        if (ip != null && sharedUdp != null)
                        {
                            string ipStr = ip.ToString();
                            byte[] ping = Encoding.UTF8.GetBytes("DROPISLAND_PING");
                            for (int attempt = 0; attempt < 3 && match == null; attempt++)
                            {
                                try { sharedUdp.Send(ping, ping.Length, new IPEndPoint(ip, port + 1)); } catch { }
                                for (int w = 0; w < 8 && match == null; w++)
                                {
                                    Thread.Sleep(100);
                                    lock (peerLock)
                                    {
                                        foreach (var p in pendingPeersById.Values)
                                            if (p.Host == ipStr || p.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) { match = p; alreadyPaired = false; break; }
                                        if (match == null)
                                        {
                                            foreach (var p in peersById.Values)
                                                if ((p.Host == ipStr || p.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) && (DateTime.UtcNow - p.LastSeenUtc).TotalSeconds < 6)
                                                { match = p; alreadyPaired = true; break; }
                                        }
                                    }
                                }
                            }
                        }
                        try
                        {
                            dlg.BeginInvoke((Action)(() => {
                                if (dlg.IsDisposed) return;
                                findBtn.Enabled = true;
                                if (ip == null)
                                {
                                    statusLbl.ForeColor = Color.FromArgb(248, 113, 113);
                                    statusLbl.Text = L.T("Could not resolve '" + host + "'. You can click 'Save as Pending'.", "Không phân giải được địa chỉ '" + host + "'. Bạn có thể bấm 'Lưu chờ kết nối'.");
                                }
                                else if (match == null)
                                {
                                    statusLbl.ForeColor = Color.FromArgb(250, 204, 21);
                                    statusLbl.Text = L.T("No DropIsland response at " + ip + ":" + port + ". Click 'Save as Pending' to keep pinging.", "Không thấy DropIsland phản hồi tại " + ip + ":" + port + ". Bấm 'Lưu chờ kết nối' để tự ping nền.");
                                }
                                else if (alreadyPaired)
                                {
                                    match.Host = host;
                                    match.Port = port;
                                    cfg.PairedPeers[match.Id] = (match.RawName ?? match.Id).Replace("|", " ") + "|" + host + "|" + port;
                                    cfg.Save();
                                    UpdateConnState();
                                    MessageBox.Show(dlg, L.T("Device '" + DisplayNameOf(match) + "' is already paired and responded!\nUpdated address: " + host + ":" + port, "Máy '" + DisplayNameOf(match) + "' đã ghép đôi sẵn và vừa phản hồi!\nĐã cập nhật địa chỉ: " + host + ":" + port), L.T("Connected", "Đã kết nối"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                                    dlg.Close();
                                }
                                else
                                {
                                    foundToPair = match;
                                    dlg.DialogResult = DialogResult.OK;
                                    dlg.Close();
                                }
                            }));
                        }
                        catch { }
                    }) { IsBackground = true }.Start();
                };

                dlg.AcceptButton = findBtn;
                dlg.CancelButton = cancelBtn;
                dlg.Controls.AddRange(new Control[] { lHost, tbHost, lPort, tbPort, lName, tbName, statusLbl, findBtn, saveBtn, cancelBtn });
                if (dlg.ShowDialog() == DialogResult.OK && foundToPair != null)
                {
                    BeginInitiatePairing(foundToPair);
                }
            }
        }

        void ShowSettingsDialog()
        {
            int origOpacity = cfg.IdleOpacity;
            string curHotkeyCombo = HotkeyHelper.NormalizeCombo(cfg.HotkeyCombo);
            bool saved = false;

            using (var dlg = new Form
            {
                Text = L.T("DropIsland Settings", "Cài đặt DropIsland"),
                Size = new Size(496, 498),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false, MinimizeBox = false,
                TopMost = true,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White
            })
            {
                var tabs = new TabControl
                {
                    Location = new Point(12, 12),
                    Size = new Size(456, 394),
                    Font = new Font("Segoe UI", 9.2f)
                };

                // ---- TAB 1: General & Appearance ----
                var tabGeneral = new TabPage(L.T("General & Appearance", "Chung & Giao diện"))
                {
                    BackColor = Color.FromArgb(24, 34, 52),
                    ForeColor = Color.White,
                    Padding = new Padding(12)
                };

                var lLang = new Label { Text = L.T("Language / Ngôn ngữ:", "Ngôn ngữ / Language:"), Location = new Point(16, 16), Size = new Size(190, 20), ForeColor = Color.FromArgb(203, 213, 225) };
                var cbLang = new ComboBox { Location = new Point(232, 13), Width = 196, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                cbLang.Items.AddRange(new object[] { "English (Default)", "Tiếng Việt" });
                cbLang.SelectedIndex = Config.NormalizeLanguage(cfg.Language) == "vi" ? 1 : 0;

                var lName = new Label { Text = L.T("Device display name:", "Tên hiển thị của máy này:"), Location = new Point(16, 52), Size = new Size(410, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbName = new TextBox { Text = cfg.Name, Location = new Point(16, 74), Width = 412, Font = new Font("Segoe UI", 9.8f), BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };

                var lStyle = new Label { Text = L.T("Island style:", "Kiểu hình đảo:"), Location = new Point(16, 112), Size = new Size(195, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var cbStyle = new ComboBox { Location = new Point(16, 134), Width = 196, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                cbStyle.Items.AddRange(new object[] { L.T("Black Hole", "Hố đen"), L.T("Storm", "Bão lốc") });
                cbStyle.SelectedIndex = cfg.Style == "storm" ? 1 : 0;

                var lScale = new Label { Text = L.T("Island size (zoom):", "Cỡ hình (zoom):"), Location = new Point(232, 112), Size = new Size(195, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var cbScale = new ComboBox { Location = new Point(232, 134), Width = 196, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                cbScale.Items.AddRange(new object[] {
                    L.T("Small (72 px)", "Nhỏ (72 px)"),
                    L.T("Medium (96 px)", "Vừa (96 px)"),
                    L.T("Large (120 px)", "Lớn (120 px)"),
                    L.T("Extra Large (144 px)", "Rất lớn (144 px)")
                });
                cbScale.SelectedIndex = cfg.Scale == "small" ? 0 : (cfg.Scale == "large" ? 2 : (cfg.Scale == "xlarge" ? 3 : 1));

                var lOpacity = new Label { Text = L.T("Idle opacity: ", "Độ mờ khi rảnh: ") + cfg.IdleOpacity + "%", Location = new Point(16, 174), Size = new Size(410, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbOpacity = new TrackBar { Location = new Point(12, 194), Width = 420, Minimum = 50, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Value = Math.Max(50, Math.Min(100, cfg.IdleOpacity)), BackColor = Color.FromArgb(24, 34, 52) };
                tbOpacity.ValueChanged += (s, e) => {
                    lOpacity.Text = L.T("Idle opacity: ", "Độ mờ khi rảnh: ") + tbOpacity.Value + "%";
                    cfg.IdleOpacity = tbOpacity.Value;
                    RenderFrame();
                };

                var chkHotkey = new CheckBox { Text = L.T("Enable toggle hotkey", "Bật phím tắt gọi đảo"), Checked = cfg.HotkeyEnabled, Location = new Point(16, 244), Size = new Size(196, 22), ForeColor = Color.FromArgb(226, 232, 240) };
                var lHkHint = new Label { Text = L.T("(Click box below & press new combo)", "(Nhấn vào ô dưới rồi bấm tổ hợp phím mới)"), Location = new Point(214, 247), Size = new Size(222, 16), ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 7.8f) };
                var tbHotkey = new TextBox { Text = HotkeyHelper.DisplayLabel(curHotkeyCombo), Location = new Point(16, 270), Width = 280, ReadOnly = true, BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.FromArgb(125, 211, 252), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), TextAlign = HorizontalAlignment.Center };
                var btnHkReset = new Button { Text = L.T("Default (Ctrl ×2)", "Mặc định (Ctrl ×2)"), Location = new Point(304, 269), Width = 124, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White, Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) };
                btnHkReset.FlatAppearance.BorderSize = 0;

                tbHotkey.Enter += (s, e) => {
                    recordingHotkey = true;
                    tbHotkey.Text = L.T("Press shortcut combo (e.g. Ctrl+Shift+D)...", "Đang nghe tổ hợp phím (vd: Ctrl+Shift+D)...");
                    tbHotkey.BackColor = Color.FromArgb(30, 58, 138);
                };
                tbHotkey.Leave += (s, e) => {
                    recordingHotkey = false;
                    tbHotkey.Text = HotkeyHelper.DisplayLabel(curHotkeyCombo);
                    tbHotkey.BackColor = Color.FromArgb(15, 23, 42);
                };
                tbHotkey.KeyDown += (s, e) => {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    string combo = HotkeyHelper.FormatFromKeyEvent(e);
                    if (combo.Length > 0)
                    {
                        curHotkeyCombo = combo;
                        tbHotkey.Text = HotkeyHelper.DisplayLabel(curHotkeyCombo);
                    }
                };
                btnHkReset.Click += (s, e) => {
                    curHotkeyCombo = "CTRLx2";
                    tbHotkey.Text = HotkeyHelper.DisplayLabel(curHotkeyCombo);
                };

                var chkAuto = new CheckBox { Text = L.T("Start with Windows", "Khởi động cùng Windows"), Checked = IsAutostart(), Location = new Point(16, 306), Size = new Size(410, 22), ForeColor = Color.FromArgb(226, 232, 240) };
                var chkSound = new CheckBox { Text = L.T("Play subtle notification sound on complete / error", "Bật âm thanh thông báo nhẹ khi nhận xong / lỗi"), Checked = cfg.SoundEnabled, Location = new Point(16, 332), Size = new Size(410, 22), ForeColor = Color.FromArgb(226, 232, 240) };

                tabGeneral.Controls.AddRange(new Control[] { lLang, cbLang, lName, tbName, lStyle, cbStyle, lScale, cbScale, lOpacity, tbOpacity, chkHotkey, lHkHint, tbHotkey, btnHkReset, chkAuto, chkSound });

                // ---- TAB 2: Transfer & Receive ----
                var tabTransfer = new TabPage(L.T("Transfer & Receive", "Truyền file & Nhận"))
                {
                    BackColor = Color.FromArgb(24, 34, 52),
                    ForeColor = Color.White,
                    Padding = new Padding(12)
                };

                var lDir = new Label { Text = L.T("Default receive folder:", "Thư mục nhận file mặc định:"), Location = new Point(16, 16), Size = new Size(410, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var tbDir = new TextBox { Text = cfg.ReceiveDir, Location = new Point(16, 38), Width = 282, Font = new Font("Segoe UI", 9.3f), BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                var browseBtn = new Button { Text = L.T("Browse...", "Chọn..."), Location = new Point(304, 37), Width = 68, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White };
                var openBtn = new Button { Text = L.T("Open", "Mở"), Location = new Point(376, 37), Width = 52, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White };
                browseBtn.FlatAppearance.BorderSize = 0; openBtn.FlatAppearance.BorderSize = 0;
                browseBtn.Click += (s, e) => {
                    using (var fbd = new FolderBrowserDialog { SelectedPath = Directory.Exists(tbDir.Text) ? tbDir.Text : cfg.ReceiveDir, Description = L.T("Select folder for received DropIsland files", "Chọn thư mục lưu file nhận từ DropIsland") })
                    {
                        if (fbd.ShowDialog(dlg) == DialogResult.OK) tbDir.Text = fbd.SelectedPath;
                    }
                };
                openBtn.Click += (s, e) => OpenFolder(tbDir.Text);

                var chkSub = new CheckBox { Text = L.T("Sort into subfolder by sender name (e.g. DropIsland\\Laptop\\...)", "Tự chia thư mục con theo tên máy gửi (vd: DropIsland\\Laptop\\...)"), Checked = cfg.SubfolderBySender, Location = new Point(16, 78), Size = new Size(416, 22), ForeColor = Color.FromArgb(226, 232, 240) };

                var lDup = new Label { Text = L.T("When file name already exists:", "Cách xử lý khi trùng tên file:"), Location = new Point(16, 114), Size = new Size(240, 18), ForeColor = Color.FromArgb(203, 213, 225) };
                var cbDup = new ComboBox { Location = new Point(16, 136), Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                cbDup.Items.AddRange(new object[] {
                    L.T("Auto rename (1), (2) (default)", "Tự thêm (1), (2) (mặc định)"),
                    L.T("Overwrite existing file", "Ghi đè file cũ"),
                    L.T("Skip if already exists", "Bỏ qua nếu đã tồn tại")
                });
                cbDup.SelectedIndex = cfg.DuplicatePolicy == "overwrite" ? 1 : (cfg.DuplicatePolicy == "skip" ? 2 : 0);

                var chkResume = new CheckBox { Text = L.T("Keep temporary (.part) files to resume after disconnects", "Giữ file tạm (.part) để Resume khi rớt mạng ngoài ý muốn"), Checked = cfg.KeepPartForResume, Location = new Point(16, 178), Size = new Size(416, 22), ForeColor = Color.FromArgb(226, 232, 240) };
                var lExp = new Label { Text = L.T("Auto-delete expired .part after:", "Tự xóa file .part quá hạn sau:"), Location = new Point(36, 208), Size = new Size(176, 20), ForeColor = Color.FromArgb(203, 213, 225) };
                var numExp = new NumericUpDown { Location = new Point(214, 205), Width = 64, Minimum = 1, Maximum = 168, Value = Math.Max(1, Math.Min(168, cfg.PartExpireHours)), BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                var lExpUnit = new Label { Text = L.T("hrs", "giờ"), Location = new Point(284, 208), Size = new Size(34, 20), ForeColor = Color.FromArgb(203, 213, 225) };
                var cleanBtn = new Button { Text = L.T("Clean .part now", "Dọn .part ngay"), Location = new Point(322, 204), Width = 106, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(51, 65, 85), ForeColor = Color.White, Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) };
                cleanBtn.FlatAppearance.BorderSize = 0;
                cleanBtn.Click += (s, e) => {
                    int removed = Net.CleanupExpiredParts(tbDir.Text, 0);
                    MessageBox.Show(dlg,
                        removed > 0
                            ? L.T("Cleaned " + removed + " temporary (.part) file(s).", "Đã dọn sạch " + removed + " file tạm (.part).")
                            : L.T("No temporary (.part) files to clean.", "Không có file tạm (.part) nào cần dọn."),
                        L.T("Clean temp files", "Dọn file tạm"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                };

                var chkConfirmLarge = new CheckBox { Text = L.T("Ask confirmation for files larger than:", "Hỏi xác nhận trước khi nhận file lớn hơn:"), Checked = cfg.ConfirmLargeFiles, Location = new Point(16, 248), Size = new Size(268, 22), ForeColor = Color.FromArgb(226, 232, 240) };
                var numLarge = new NumericUpDown { Location = new Point(288, 246), Width = 86, Minimum = 10, Maximum = 102400, Increment = 128, Value = Math.Max(10, Math.Min(102400, cfg.LargeFileThresholdMB)), BackColor = Color.FromArgb(15, 23, 42), ForeColor = Color.White };
                var lMb = new Label { Text = "MB", Location = new Point(380, 249), Size = new Size(36, 20), ForeColor = Color.FromArgb(203, 213, 225) };

                var lEncNote = new Label { Text = L.T("🔒 All transfers are end-to-end encrypted (ECDH P-256 + AES-256).", "🔒 Mọi kết nối truyền file đều được mã hóa đầu-cuối (ECDH P-256 + AES-256)."), Location = new Point(16, 288), Size = new Size(416, 22), ForeColor = Color.FromArgb(52, 211, 153), Font = new Font("Segoe UI", 8.3f) };

                tabTransfer.Controls.AddRange(new Control[] { lDir, tbDir, browseBtn, openBtn, chkSub, lDup, cbDup, chkResume, lExp, numExp, lExpUnit, cleanBtn, chkConfirmLarge, numLarge, lMb, lEncNote });

                tabs.TabPages.Add(tabGeneral);
                tabs.TabPages.Add(tabTransfer);

                var saveBtn = new Button { Text = L.T("Save Settings", "Lưu cài đặt"), Location = new Point(272, 416), Width = 112, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold) };
                var cancelBtn = new Button { Text = L.T("Cancel", "Hủy"), Location = new Point(392, 416), Width = 76, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(71, 85, 105), ForeColor = Color.White };
                saveBtn.FlatAppearance.BorderSize = 0; cancelBtn.FlatAppearance.BorderSize = 0;

                saveBtn.Click += (s, e) => {
                    string newName = (tbName.Text ?? "").Trim();
                    string newDir = (tbDir.Text ?? "").Trim();
                    if (string.IsNullOrEmpty(newName)) { MessageBox.Show(dlg, L.T("Device name cannot be empty.", "Tên máy không được để trống."), L.T("Error", "Lỗi"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    if (string.IsNullOrEmpty(newDir)) { MessageBox.Show(dlg, L.T("Receive folder cannot be empty.", "Thư mục nhận không được để trống."), L.T("Error", "Lỗi"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    try { Directory.CreateDirectory(newDir); }
                    catch (Exception ex) { MessageBox.Show(dlg, L.T("Could not create receive folder:\n", "Không tạo được thư mục nhận:\n") + ex.Message, L.T("Error", "Lỗi"), MessageBoxButtons.OK, MessageBoxIcon.Error); return; }

                    cfg.Language = cbLang.SelectedIndex == 1 ? "vi" : "en";
                    cfg.Name = newName;
                    cfg.ReceiveDir = newDir;
                    cfg.IdleOpacity = tbOpacity.Value;
                    cfg.HotkeyEnabled = chkHotkey.Checked;
                    cfg.HotkeyCombo = HotkeyHelper.NormalizeCombo(curHotkeyCombo);
                    cfg.SoundEnabled = chkSound.Checked;
                    cfg.SubfolderBySender = chkSub.Checked;
                    cfg.DuplicatePolicy = cbDup.SelectedIndex == 1 ? "overwrite" : (cbDup.SelectedIndex == 2 ? "skip" : "rename");
                    cfg.KeepPartForResume = chkResume.Checked;
                    cfg.PartExpireHours = (int)numExp.Value;
                    cfg.ConfirmLargeFiles = chkConfirmLarge.Checked;
                    cfg.LargeFileThresholdMB = (int)numLarge.Value;
                    SetAutostart(chkAuto.Checked);

                    string newStyle = cbStyle.SelectedIndex == 1 ? "storm" : "blackhole";
                    string newScale = cbScale.SelectedIndex == 0 ? "small" : (cbScale.SelectedIndex == 2 ? "large" : (cbScale.SelectedIndex == 3 ? "xlarge" : "medium"));
                    SetStyle(newStyle);
                    SetScale(newScale);

                    saved = true;
                    cfg.Save();
                    tray.Text = "DropIsland - " + cfg.Name;
                    ApplyLanguage();
                    Log("luu cai dat: lang=" + cfg.Language + " name=" + cfg.Name + " style=" + cfg.Style + " scale=" + cfg.Scale + " opacity=" + cfg.IdleOpacity + " hotkey=" + cfg.HotkeyCombo + " dup=" + cfg.DuplicatePolicy + " resume=" + cfg.KeepPartForResume);
                    dlg.Close();
                };

                dlg.FormClosed += (s, e) => {
                    recordingHotkey = false;
                    if (!saved) { cfg.IdleOpacity = origOpacity; RenderFrame(); }
                };
                dlg.AcceptButton = saveBtn;
                dlg.CancelButton = cancelBtn;
                dlg.Controls.AddRange(new Control[] { tabs, saveBtn, cancelBtn });
                dlg.ShowDialog();
            }
        }

        // ---- AlwaysOnTop (dong bo dao + bang thong bao + tooltip + ve tinh) ----
        void SetAlwaysOnTop(bool on)
        {
            cfg.AlwaysOnTop = on;
            ApplyTopMost(on);
            cfg.Save();
            if (pillTopItem != null) pillTopItem.Checked = on;
            if (trayTopItem != null) trayTopItem.Checked = on;
            Log("alwaysOnTop=" + on);
        }

        void ApplyTopMost(bool top)
        {
            TopMost = top;
            Win32.SetWindowPos(Handle, top ? Win32.HWND_TOPMOST : Win32.HWND_NOTOPMOST, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (notifPanel != null)
            {
                notifPanel.TopMost = top;
                if (notifPanel.Visible)
                    Win32.SetWindowPos(notifPanel.Handle, top ? Win32.HWND_TOPMOST : Win32.HWND_NOTOPMOST, 0, 0, 0, 0,
                        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }
            if (transferPanel != null)
            {
                transferPanel.TopMost = top;
                if (transferPanel.Visible)
                    Win32.SetWindowPos(transferPanel.Handle, top ? Win32.HWND_TOPMOST : Win32.HWND_NOTOPMOST, 0, 0, 0, 0,
                        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }
            if (statusPill != null) statusPill.TopMost = top;
            foreach (var sf in satForms) sf.TopMost = top;
        }

        void InstallKeyboardHook()
        {
            try
            {
                kbProc = KeyboardHookCallback;
                using (var cur = System.Diagnostics.Process.GetCurrentProcess())
                using (var mod = cur.MainModule)
                    kbHook = SetWindowsHookEx(13, kbProc, GetModuleHandle(mod.ModuleName), 0);
                Log("installed WH_KEYBOARD_LL ok=" + (kbHook != IntPtr.Zero));
            }
            catch (Exception ex) { Log("loi cai keyboard hook: " + ex.Message); }
        }

        IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && cfg.HotkeyEnabled && !recordingHotkey)
            {
                int msg = wParam.ToInt32();
                int vk = Marshal.ReadInt32(lParam);
                bool isCtrl = (vk == 0xA2 || vk == 0xA3 || vk == 0x11);
                bool isAlt = (vk == 0xA4 || vk == 0xA5 || vk == 0x12);
                bool isShift = (vk == 0xA0 || vk == 0xA1 || vk == 0x10);
                bool isDown = (msg == 0x0100 || msg == 0x0104);
                bool isUp = (msg == 0x0101 || msg == 0x0105);

                if (isCtrl) { if (isDown) ctrlIsDown = true; else if (isUp) ctrlIsDown = false; }
                if (isAlt) { if (isDown) altIsDown = true; else if (isUp) altIsDown = false; }
                if (isShift) { if (isDown) shiftIsDown = true; else if (isUp) shiftIsDown = false; }

                bool isDoubleCtrl, needCtrl, needAlt, needShift; int targetVk;
                if (HotkeyHelper.Parse(cfg.HotkeyCombo, out isDoubleCtrl, out needCtrl, out needAlt, out needShift, out targetVk))
                {
                    if (isDoubleCtrl)
                    {
                        if (isCtrl)
                        {
                            if (isDown && ctrlTapTimesMs.Count == 0 && !otherKeyPressed) { }
                            if (isDown) otherKeyPressed = false;
                            else if (isUp)
                            {
                                if (!otherKeyPressed && !altIsDown && !shiftIsDown)
                                {
                                    long now = Environment.TickCount;
                                    ctrlTapTimesMs.Add(now);
                                    ctrlTapTimesMs.RemoveAll(t => unchecked(now - t) > 600 || unchecked(now - t) < 0);
                                    if (ctrlTapTimesMs.Count >= 2)
                                    {
                                        ctrlTapTimesMs.Clear();
                                        try { BeginInvoke((Action)(() => ToggleBringToTop("ctrl_x2"))); } catch { }
                                    }
                                }
                                else ctrlTapTimesMs.Clear();
                            }
                        }
                        else if (isDown)
                        {
                            otherKeyPressed = true;
                            ctrlTapTimesMs.Clear();
                        }
                    }
                    else if (isDown && !isCtrl && !isAlt && !isShift && vk == targetVk)
                    {
                        if (ctrlIsDown == needCtrl && altIsDown == needAlt && shiftIsDown == needShift)
                        {
                            long now = Environment.TickCount;
                            if (unchecked(now - lastComboFireMs) > 350)
                            {
                                lastComboFireMs = now;
                                string lbl = cfg.HotkeyCombo;
                                try { BeginInvoke((Action)(() => ToggleBringToTop(lbl))); } catch { }
                            }
                        }
                    }
                }
            }
            return CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        void ToggleHideIsland()
        {
            if (!userHidden) HideIslandByUser();
            else ShowAndLockTopMost();
        }

        void HideIslandByUser()
        {
            userHidden = true;
            expanded = false;
            HideSatellites();
            if (statusPill != null && statusPill.Visible) statusPill.Hide();
            if (notifPanel != null && notifPanel.Visible) notifPanel.Hide();
            if (transferPanel != null && transferPanel.Visible) transferPanel.Hide();
            renderTimer.Stop();
            Visible = false;
            Log("an dao userHidden=True unread=" + unread + " center=" + centerPt.X + "," + centerPt.Y);
        }

        bool IsIslandOccluded(out string reason)
        {
            reason = "unobstructed";
            if (!Visible || IsDisposed || !IsHandleCreated) return true;
            var islandRect = new Rectangle(centerPt.X - baseSize / 2, centerPt.Y - baseSize / 2, baseSize, baseSize);
            uint myPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            const int G = 12;
            bool[,] covered = new bool[G, G];
            int coveredCount = 0;
            var clsBuf = new StringBuilder(128);

            IntPtr cur = Win32.GetTopWindow(IntPtr.Zero);
            while (cur != IntPtr.Zero && cur != Handle)
            {
                if (Win32.IsWindowVisible(cur) && !Win32.IsIconic(cur))
                {
                    int cloaked = 0;
                    if (!(Win32.DwmGetWindowAttribute(cur, Win32.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0))
                    {
                        uint pid;
                        Win32.GetWindowThreadProcessId(cur, out pid);
                        if (pid != myPid)
                        {
                            clsBuf.Clear();
                            Win32.GetClassName(cur, clsBuf, 128);
                            string cls = clsBuf.ToString();
                            if (cls != "Progman" && cls != "WorkerW" && cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd")
                            {
                                Win32.RECT r;
                                if (Win32.GetWindowRect(cur, out r) && r.Right > r.Left && r.Bottom > r.Top)
                                {
                                    var wr = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                                    if (wr.IntersectsWith(islandRect))
                                    {
                                        if (wr.Contains(centerPt.X, centerPt.Y))
                                        {
                                            reason = "center_covered_by=" + cls;
                                            return true;
                                        }
                                        for (int gy = 0; gy < G; gy++)
                                        {
                                            int py = islandRect.Top + (int)((gy + 0.5) * islandRect.Height / G);
                                            for (int gx = 0; gx < G; gx++)
                                            {
                                                if (covered[gx, gy]) continue;
                                                int px = islandRect.Left + (int)((gx + 0.5) * islandRect.Width / G);
                                                if (wr.Contains(px, py))
                                                {
                                                    covered[gx, gy] = true;
                                                    coveredCount++;
                                                }
                                            }
                                        }
                                        if (coveredCount > (G * G) / 2)
                                        {
                                            reason = "area_" + (coveredCount * 100 / (G * G)) + "pct_covered_by=" + cls;
                                            return true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                cur = Win32.GetWindow(cur, Win32.GW_HWNDNEXT);
            }
            return false;
        }

        void LockTopMostAndRaise()
        {
            ApplyTopMost(true);
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (notifPanel != null && notifPanel.Visible)
                Win32.SetWindowPos(notifPanel.Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (pillTopItem != null) pillTopItem.Checked = true;
            if (trayTopItem != null) trayTopItem.Checked = true;
        }

        void PushBottomUnlock()
        {
            ApplyTopMost(false);
            Win32.SetWindowPos(Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (notifPanel != null && notifPanel.Visible)
                Win32.SetWindowPos(notifPanel.Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (pillTopItem != null) pillTopItem.Checked = false;
            if (trayTopItem != null) trayTopItem.Checked = false;
        }

        void ShowAndLockTopMost()
        {
            userHidden = false;
            hiddenFullscreen = false;
            lastTickMs = Environment.TickCount;
            RenderFrame();
            Visible = true;
            LockTopMostAndRaise();
            pulseActive = true; pulseElapsedSec = 0;
            renderTimer.Interval = ACTIVE_TICK_MS;
            renderTimer.Start();
            Log("hien dao + khoa luon tren cung topMost=" + TopMost + " unread=" + unread + " center=" + centerPt.X + "," + centerPt.Y);
        }

        void ToggleBringToTop(string trigger)
        {
            if (userHidden || hiddenFullscreen || !Visible)
            {
                ShowAndLockTopMost();
                Log("hotkey " + trigger + " cycle=SHOW_AND_TOPMOST topMost=" + TopMost);
                RenderFrame();
                return;
            }
            string occReason;
            bool occluded = IsIslandOccluded(out occReason);
            if (occluded)
            {
                LockTopMostAndRaise();
                pulseActive = true; pulseElapsedSec = 0;
                renderTimer.Interval = ACTIVE_TICK_MS;
                Log("hotkey " + trigger + " cycle=RAISE_TOPMOST occluded=True reason=" + occReason + " topMost=" + TopMost);
            }
            else
            {
                PushBottomUnlock();
                Log("hotkey " + trigger + " cycle=PUSH_BOTTOM occluded=False topMost=" + TopMost);
            }
            RenderFrame();
        }

        // ---- Trang thai ket noi & nhan trang thai polish ----
        void UpdateConnState()
        {
            var all = SnapshotPeers();
            ConnState next = AggregateConnState(all);
            if (next != connState)
            {
                var prev = connState;
                connState = next;
                if (next == ConnState.Offline) expanded = false;
                if (next != ConnState.Online) statusFlashLeftSec = 3.5;
                else statusFlashLeftSec = 0;
                Log("trang thai ket noi tong hop peers=" + all.Count + " " + prev + " -> " + next);
                UpdateStatusPill();
                RenderFrame();
            }
            UpdateRoutePill(all);
            if (satellitesShown)
            {
                var map = new Dictionary<string, PeerInfo>();
                for (int i = 0; i < all.Count; i++) map[all[i].Id] = all[i];
                for (int i = 0; i < satForms.Count; i++)
                {
                    var sf = satForms[i];
                    if (!sf.Visible || sf.IsOverflow) continue;
                    PeerInfo pi;
                    if (!map.TryGetValue(sf.PeerId, out pi)) continue;
                    ConnState pst = ConnStateOf(pi);
                    RouteKind prk = (pst == ConnState.Offline) ? RouteKind.Unknown : RouteHelper.ClassifyHost(pi.Host);
                    if (sf.State != pst || sf.Route != prk)
                    {
                        var oldRk = sf.Route;
                        sf.State = pst;
                        sf.Route = prk;
                        sf.PaintSatellite();
                        if (oldRk != prk) Log("duong gui ve tinh thay doi peer=" + DisplayNameOf(pi) + " host=" + pi.Host + " state=" + pst + " route=" + oldRk + " -> " + prk);
                    }
                }
            }
        }

        void UpdateRoutePill(List<PeerInfo> allPeers = null)
        {
            if (IsDisposed || !IsHandleCreated) return;
            var all = allPeers ?? SnapshotPeers();
            bool canShow = !hiddenFullscreen && Visible && !satellitesShown && !expanded &&
                           (notifPanel == null || !notifPanel.Visible) && all.Count == 1;
            if (!canShow)
            {
                if (routePill != null && routePill.Visible) routePill.Hide();
                if (lastRoutePillKey.Length > 0) lastRoutePillKey = "";
                return;
            }
            var peer = all[0];
            ConnState st = ConnStateOf(peer);
            RouteKind rk = (st == ConnState.Offline) ? RouteKind.Unknown : RouteHelper.ClassifyHost(peer.Host);
            if (st == ConnState.Offline || rk == RouteKind.Unknown)
            {
                if (routePill != null && routePill.Visible) routePill.Hide();
                string offKey = peer.Id + "|" + st + "|none";
                if (lastRoutePillKey != offKey)
                {
                    lastRoutePillKey = offKey;
                    Log("an nhan duong gui dao chinh peer=" + DisplayNameOf(peer) + " state=" + st + " host=" + peer.Host);
                }
                return;
            }
            string key = peer.Id + "|" + st + "|" + rk + "|" + centerPt.X + "," + centerPt.Y + "|" + baseSize + "|" + TopMost;
            if (key == lastRoutePillKey && routePill != null && routePill.Visible) return;
            bool routeChanged = !lastRoutePillKey.Contains("|" + rk + "|");
            lastRoutePillKey = key;
            if (routePill == null) routePill = new RoutePillForm();
            routePill.ShowRoute(rk, centerPt, baseSize, TopMost);
            if (routeChanged) Log("nhan duong gui dao chinh peer=" + DisplayNameOf(peer) + " host=" + peer.Host + " state=" + st + " route=" + rk);
        }

        void UpdateStatusPill()
        {
            if (IsDisposed || !IsHandleCreated) return;
            bool anyPanelOpen = (notifPanel != null && notifPanel.Visible) || (transferPanel != null && transferPanel.Visible);
            if (!hiddenFullscreen && Visible && hintPillLeftSec > 0 && !satellitesShown && !anyPanelOpen)
            {
                if (statusPill == null) statusPill = new StatusPillForm();
                statusPill.ShowStatus(hintPillText, ConnState.Online, centerPt, baseSize, TopMost, true);
                return;
            }
            if (!hiddenFullscreen && Visible && overlayMode == OverlayMode.Transfer && !satellitesShown && !anyPanelOpen)
            {
                string sp = FormatSpeed(transferSpeedBps);
                string eta = FormatEta(transferEtaSec);
                int qCnt = QueuedSendCount();
                string info = (transferDir == "send" ? L.T("Sending ", "Gửi ") : L.T("Receiving ", "Nhận ")) + transferIndex + "/" + transferTotal;
                if (sp.Length > 0) info += " · " + sp;
                if (eta.Length > 0) info += " · " + eta;
                if (qCnt > 0) info += L.T(" (" + qCnt + " queued)", " (chờ " + qCnt + ")");
                if (baseSize < 96 || hovered)
                {
                    if (statusPill == null) statusPill = new StatusPillForm();
                    statusPill.ShowStatus(info + (hovered ? L.T(" · Click to view", " · Nhấn xem") : ""), ConnState.Online, centerPt, baseSize, TopMost, true);
                    return;
                }
            }
            bool wantShow = !hiddenFullscreen && Visible && connState != ConnState.Online &&
                            (hovered || statusFlashLeftSec > 0) && !anyPanelOpen && !satellitesShown;
            if (!wantShow)
            {
                if (statusPill != null && statusPill.Visible) statusPill.Hide();
                return;
            }
            string msg = connState == ConnState.Offline ? L.T("No connection", "Không có kết nối") : L.T("Unstable connection", "Kết nối không ổn định");
            if (statusPill == null) statusPill = new StatusPillForm();
            statusPill.ShowStatus(msg, connState, centerPt, baseSize, TopMost, false);
            UpdateRoutePill();
        }

        // ---- Ve tinh chon may (tu 3 may tro len: TAT CA may dich thanh ve tinh ngang nhau) ----
        static double NormAngle(double a)
        {
            while (a <= -Math.PI) a += Math.PI * 2.0;
            while (a > Math.PI) a -= Math.PI * 2.0;
            return a;
        }

        static bool IsCenterInsideSafe(double x, double y, Rectangle wa)
        {
            return x >= wa.Left + 65 && x <= wa.Right - 65 && y >= wa.Top + 56 && y <= wa.Bottom - 42;
        }

        static void FindBestArc(Point origin, double radius, Rectangle wa, out double arcStart, out double arcEnd, out double arcSpan)
        {
            const int N = 72;
            bool[] ok = new bool[N];
            for (int i = 0; i < N; i++)
            {
                double a = (i * 2.0 * Math.PI) / N;
                double px = origin.X + Math.Cos(a) * radius;
                double py = origin.Y + Math.Sin(a) * radius;
                ok[i] = IsCenterInsideSafe(px, py, wa);
            }
            int allOk = 0;
            for (int i = 0; i < N; i++) if (ok[i]) allOk++;
            if (allOk == N) { arcStart = -Math.PI / 2.0; arcEnd = -Math.PI / 2.0 + Math.PI * 2.0; arcSpan = Math.PI * 2.0; return; }
            if (allOk == 0)
            {
                double dx = (wa.Left + wa.Width / 2.0) - origin.X;
                double dy = (wa.Top + wa.Height / 2.0) - origin.Y;
                double m = Math.Atan2(dy, dx);
                arcStart = m - 0.55; arcEnd = m + 0.55; arcSpan = 1.1; return;
            }
            int bestStart = 0, bestLen = 0;
            for (int i = 0; i < N; i++)
            {
                if (!ok[i]) continue;
                int prev = (i - 1 + N) % N;
                if (ok[prev]) continue;
                int len = 0;
                while (len < N && ok[(i + len) % N]) len++;
                if (len > bestLen) { bestLen = len; bestStart = i; }
            }
            arcStart = (bestStart * 2.0 * Math.PI) / N;
            arcSpan = ((bestLen - 1) * 2.0 * Math.PI) / N;
            arcEnd = arcStart + arcSpan;
        }

        Point[] ComputeSatelliteCenters(int count, Rectangle wa)
        {
            var pts = new Point[count];
            int satD = 114;
            int satW = satD + SatelliteForm.PAD_SIDE * 2;
            int satH = SatelliteForm.PAD_TOP + SatelliteForm.LABEL_H + SatelliteForm.LABEL_GAP + satD + SatelliteForm.ROUTE_SLOT + SatelliteForm.PAD_BOTTOM;
            int topOff = SatelliteForm.PAD_TOP + SatelliteForm.LABEL_H + SatelliteForm.LABEL_GAP + satD / 2;
            int botOff = satH - topOff;
            int halfW = satW / 2;

            int nearMargin = 240;
            bool nearL = (centerPt.X - wa.Left) < nearMargin;
            bool nearR = (wa.Right - centerPt.X) < nearMargin;
            bool nearT = (centerPt.Y - wa.Top) < nearMargin;
            bool nearB = (wa.Bottom - centerPt.Y) < nearMargin;

            double startDeg = 0, endDeg = 360, r = 228;
            bool fullCircle = false;
            double extraR = 28.0;

            if ((nearL || nearR) && (nearT || nearB))
            {
                // 4 GOC: tang ban kinh phu hop voi ve tinh 1.5x + nhan duong gui phia duoi
                if (nearL && nearT) { startDeg = 0; endDeg = 90; }
                else if (nearR && nearT) { startDeg = 90; endDeg = 180; }
                else if (nearR && nearB) { startDeg = 180; endDeg = 270; }
                else { startDeg = 270; endDeg = 360; }
                if (count <= 2) { r = 212 + extraR; if (count == 2) { startDeg += 18; endDeg -= 18; } }
                else if (count == 3) r = 252 + extraR;
                else if (count == 4) r = 302 + extraR;
                else r = 352 + extraR;
            }
            else if (nearT || nearB || nearL || nearR)
            {
                // 4 VIEN: nua duong tron rong rai cho co 1.5x
                if (nearT) { startDeg = 0; endDeg = 180; }
                else if (nearB) { startDeg = 180; endDeg = 360; }
                else if (nearL) { startDeg = -90; endDeg = 90; }
                else { startDeg = 90; endDeg = 270; }
                r = ((count <= 3) ? 216 : 246) + extraR;
            }
            else
            {
                // GIUA MAN HINH: vong tron 360 deg deu, du khoang ho cho dong hat
                fullCircle = true;
                startDeg = -90;
                r = ((count >= 5) ? 222 : 204) + extraR;
            }

            double maxFitR = Math.Min(wa.Width, wa.Height) - Math.Max(satW, satH) - 18.0;
            if (r > maxFitR) r = Math.Max(expandedSize * 0.5 + satD * 0.65, maxFitR);

            for (int i = 0; i < count; i++)
            {
                double deg;
                if (count == 1) deg = fullCircle ? startDeg : (startDeg + endDeg) * 0.5;
                else if (fullCircle) deg = startDeg + (360.0 * i) / count;
                else deg = startDeg + ((endDeg - startDeg) * i) / (count - 1);
                double rad = deg * Math.PI / 180.0;
                int sx = centerPt.X + (int)Math.Round(Math.Cos(rad) * r);
                int sy = centerPt.Y + (int)Math.Round(Math.Sin(rad) * r);
                sx = Math.Max(wa.Left + halfW + 2, Math.Min(wa.Right - halfW - 2, sx));
                sy = Math.Max(wa.Top + topOff + 2, Math.Min(wa.Bottom - botOff - 2, sy));
                pts[i] = new Point(sx, sy);
            }
            return pts;
        }

        void ShowSatellitesIfMulti()
        {
            var all = SnapshotPeers();
            // Chi 2 may (1 may dich): KHONG hien ve tinh
            if (all.Count <= 1) { HideSatellites(); return; }
            satHideTimer.Stop();
            satellitesShown = true;
            UpdateStatusPill();

            var wa = Screen.FromPoint(centerPt).WorkingArea;
            bool hasOverflow = all.Count > MAX_SATELLITE_SLOTS;
            int count = hasOverflow ? MAX_SATELLITE_SLOTS : all.Count;
            Point[] centers = ComputeSatelliteCenters(count, wa);

            while (satForms.Count < count)
                satForms.Add(new SatelliteForm(OnSatelliteDrop, OnSatelliteHover, OnSatelliteClick));

            var logSb = new StringBuilder();
            for (int i = 0; i < satForms.Count; i++)
            {
                if (i >= count) { satForms[i].Hide(); continue; }
                if (hasOverflow && i == count - 1)
                {
                    int rem = all.Count - MAX_DIRECT_PEERS_WHEN_OVERFLOW;
                    satForms[i].ShowAt(centers[i], centerPt, "__overflow__", "+" + rem + L.T(" more", " máy"), -1, ConnState.Online, true, TopMost, -1.0);
                    var ab = satForms[i].ActualBounds;
                    logSb.Append(" [+" + rem + " @" + ab.X + "," + ab.Y + "," + ab.Width + "x" + ab.Height + "]");
                }
                else
                {
                    var peer = all[i];
                    int pIdx = PlanetRenderer.PlanetIndexForId(peer.Id);
                    var st = ConnStateOf(peer);
                    RouteKind rk = (st == ConnState.Offline) ? RouteKind.Unknown : RouteHelper.ClassifyHost(peer.Host);
                    double initPh = (i * 0.31) % 1.0;
                    satForms[i].ShowAt(centers[i], centerPt, peer.Id, DisplayNameOf(peer), pIdx, st, false, TopMost, initPh, rk);
                    var ab = satForms[i].ActualBounds;
                    logSb.Append(" [" + DisplayNameOf(peer) + ":" + st + ":" + PlanetRenderer.Names[pIdx] + ":" + rk + " @" + ab.X + "," + ab.Y + "," + ab.Width + "x" + ab.Height + "]");
                }
            }
            Log("hien ve tinh totalPeers=" + all.Count + " shown=" + count + " overflow=" + hasOverflow + " center=" + centerPt.X + "," + centerPt.Y + " wa=" + wa.Left + "," + wa.Top + "," + wa.Width + "x" + wa.Height + logSb.ToString());
        }

        void OnSatelliteHover(SatelliteForm sf)
        {
            if (sf.IsHighlighted)
            {
                satHideTimer.Stop();
                // Lam mo cac ve tinh con lai khi re file len 1 ve tinh!
                foreach (var other in satForms)
                {
                    if (!other.Visible || other == sf) continue;
                    if (!other.IsDimmed) { other.IsDimmed = true; other.PaintSatellite(); }
                }
                if (sf.IsOverflow) ShowOverflowPicker(sf);
            }
            else
            {
                bool anyHov = false;
                foreach (var o in satForms) if (o.Visible && o.IsHighlighted) { anyHov = true; break; }
                if (!anyHov)
                {
                    foreach (var o in satForms)
                        if (o.Visible && o.IsDimmed) { o.IsDimmed = false; o.PaintSatellite(); }
                }
                ScheduleHideSatellites();
            }
        }

        void OnSatelliteClick(SatelliteForm sf)
        {
            if (sf.IsOverflow) ShowOverflowPicker(sf);
        }

        void OnSatelliteDrop(SatelliteForm sf, string[] files)
        {
            if (sf.IsOverflow) { ShowOverflowPicker(sf); return; }
            PeerInfo peer = null;
            lock (peerLock) peersById.TryGetValue(sf.PeerId, out peer);
            HideSatellites();
            Collapse();
            if (peer != null) StartSendFlow(peer, files);
        }

        void ShowOverflowPicker(SatelliteForm anchor)
        {
            if (overflowPanel == null)
            {
                overflowPanel = new Form
                {
                    FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = TopMost,
                    StartPosition = FormStartPosition.Manual, BackColor = Color.FromArgb(15, 23, 42),
                    Width = 284, AllowDrop = true
                };
                overflowPanel.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; satHideTimer.Stop(); } };
                overflowPanel.DragOver += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; satHideTimer.Stop(); } };
            }
            overflowPanel.TopMost = TopMost;
            overflowPanel.Controls.Clear();
            var all = SnapshotPeers();
            var rem = all.Count > MAX_DIRECT_PEERS_WHEN_OVERFLOW
                ? all.GetRange(MAX_DIRECT_PEERS_WHEN_OVERFLOW, all.Count - MAX_DIRECT_PEERS_WHEN_OVERFLOW)
                : new List<PeerInfo>();
            int y = 4;
            foreach (var p in rem)
            {
                var peer = p;
                var st = ConnStateOf(peer);
                int pIdx = PlanetRenderer.PlanetIndexForId(peer.Id);
                string dot = st == ConnState.Online ? "● " : (st == ConnState.Unstable ? "◐ " : "○ ");
                string suffix = st == ConnState.Offline ? L.T(" (offline)", " (mất kết nối)") : (st == ConnState.Unstable ? L.T(" (unstable)", " (chập chờn)") : "");
                var btn = new Button
                {
                    Text = dot + DisplayNameOf(peer) + suffix, Location = new Point(5, y), Size = new Size(274, 38),
                    FlatStyle = FlatStyle.Flat,
                    ForeColor = st == ConnState.Offline ? Color.FromArgb(165, 180, 198) : Color.White,
                    BackColor = Color.FromArgb(30, 41, 59),
                    Font = new Font("Segoe UI", 10.6f, FontStyle.Bold),
                    AllowDrop = true, TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(8, 0, 4, 0)
                };
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.BorderColor = st == ConnState.Offline ? Color.FromArgb(71, 85, 105) : PlanetRenderer.DotColors[pIdx];
                btn.DragEnter += (s, e) => {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effect = DragDropEffects.Copy; satHideTimer.Stop();
                        btn.BackColor = Color.FromArgb(51, 65, 85);
                    }
                };
                btn.DragOver += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; satHideTimer.Stop(); } };
                btn.DragLeave += (s, e) => { btn.BackColor = Color.FromArgb(30, 41, 59); };
                btn.DragDrop += (s, e) => {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    overflowPanel.Hide(); HideSatellites(); Collapse();
                    if (files != null && files.Length > 0) StartSendFlow(peer, files);
                };
                btn.Click += (s, e) => { overflowPanel.Hide(); };
                overflowPanel.Controls.Add(btn);
                y += 42;
            }
            overflowPanel.Height = y + 4;
            var ac = anchor.Center;
            var wa = Screen.FromPoint(ac).WorkingArea;
            int px = Math.Max(wa.Left + 4, Math.Min(wa.Right - overflowPanel.Width - 4, ac.X - overflowPanel.Width / 2));
            int py = ac.Y - overflowPanel.Height - 60;
            if (py < wa.Top + 4) py = Math.Min(wa.Bottom - overflowPanel.Height - 4, ac.Y + 38);
            overflowPanel.Location = new Point(px, py);
            overflowPanel.Show();
            Log("mo menu tran +N count=" + rem.Count + " loc=" + px + "," + py + " size=" + overflowPanel.Width + "x" + overflowPanel.Height);
        }

        void ScheduleHideSatellites()
        {
            if (!satellitesShown) return;
            satHideTimer.Stop();
            satHideTimer.Start();
        }

        void CheckHideSatellites()
        {
            satHideTimer.Stop();
            if (!satellitesShown) return;
            var cur = Cursor.Position;
            // Neu chuot con tren dao chinh, bat ky ve tinh nao, hoac bang overflow thi giu nguyen
            var mainRect = new Rectangle(Location, Size); mainRect.Inflate(14, 14);
            if (mainRect.Contains(cur)) return;
            foreach (var sf in satForms)
            {
                if (!sf.Visible) continue;
                var sr = sf.ActualBounds;
                if (sr.Width <= 0 || sr.Height <= 0) sr = new Rectangle(sf.Location, sf.Size);
                sr.Inflate(10, 10);
                if (sr.Contains(cur)) return;
            }
            if (overflowPanel != null && overflowPanel.Visible)
            {
                var or = new Rectangle(overflowPanel.Location, overflowPanel.Size); or.Inflate(8, 8);
                if (or.Contains(cur)) return;
            }
            HideSatellites();
        }

        void HideSatellites()
        {
            satHideTimer.Stop();
            if (overflowPanel != null && overflowPanel.Visible) overflowPanel.Hide();
            foreach (var sf in satForms) { sf.IsDimmed = false; sf.TransferMode = SatTransferMode.None; if (sf.Visible) sf.Hide(); }
            if (satellitesShown) { satellitesShown = false; Log("thu gon ve tinh"); }
            UpdateRoutePill();
        }

        void SetStyle(string style)
        {
            style = Config.NormalizeStyle(style);
            cfg.Style = style; cfg.HasStyleKey = true;
            cfg.Save();
            HideSatellites();
            Log("doi kieu hinh style=" + style + " center=" + centerPt.X + "," + centerPt.Y);
            RenderFrame();
        }

        void SetScale(string scale)
        {
            scale = Config.NormalizeScale(scale);
            cfg.Scale = scale; cfg.HasScaleKey = true;
            baseSize = EvenSize(Config.ScaleToBaseSize(scale));
            expandedSize = EvenSize(Config.ScaleToExpandedSize(scale));
            if (!expanded) currentSizeF = baseSize;
            centerPt = ClampCenter(centerPt, baseSize);
            cfg.X = centerPt.X - baseSize / 2;
            cfg.Y = centerPt.Y - baseSize / 2;
            cfg.Save();
            Log("doi co hinh scale=" + scale + " base=" + baseSize + " center=" + centerPt.X + "," + centerPt.Y + " loc=" + cfg.X + "," + cfg.Y);
            RenderFrame();
            if (notifPanel != null && notifPanel.Visible) BuildNotifPanel();
        }

        void OpenReceived(string path)
        {
            try {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
                else System.Diagnostics.Process.Start(cfg.ReceiveDir);
            } catch (Exception ex) { Log("loi mo Explorer: " + ex.Message); }
        }

        // ---- Animation loop + per-pixel alpha layered rendering ----
        void OnRenderTick(object sender, EventArgs e)
        {
            if (hiddenFullscreen || !Visible) return;
            long nowMs = Environment.TickCount;
            double dt = (nowMs - lastTickMs) / 1000.0;
            if (dt < 0 || dt > 0.5) dt = 0.05;
            lastTickMs = nowMs;

            if (statusFlashLeftSec > 0)
            {
                statusFlashLeftSec -= dt;
                if (statusFlashLeftSec <= 0) { statusFlashLeftSec = 0; UpdateStatusPill(); }
            }
            if (hintPillLeftSec > 0)
            {
                hintPillLeftSec -= dt;
                if (hintPillLeftSec <= 0) { hintPillLeftSec = 0; UpdateStatusPill(); }
            }

            double targetSize = (expanded && connState != ConnState.Offline) ? expandedSize : baseSize;
            if (pulseActive)
            {
                pulseElapsedSec += dt;
                if (pulseElapsedSec >= PULSE_DURATION_SEC) pulseActive = false;
                else
                {
                    double pt = Math.Sin((pulseElapsedSec / PULSE_DURATION_SEC) * Math.PI);
                    targetSize = baseSize * (1.0 + 0.16 * pt);
                }
            }

            bool isActive = expanded || swirlActive || bounceFailActive || pulseActive || overlayMode != OverlayMode.Idle ||
                            Math.Abs(currentSizeF - targetSize) > 0.5;
            int wantInterval = isActive ? ACTIVE_TICK_MS : IDLE_TICK_MS;
            if (renderTimer.Interval != wantInterval) renderTimer.Interval = wantInterval;

            if (Math.Abs(currentSizeF - targetSize) > 0.4)
            {
                double k = 1.0 - Math.Exp(-18.0 * dt);
                currentSizeF += (targetSize - currentSizeF) * k;
                if (Math.Abs(currentSizeF - targetSize) <= 0.6) currentSizeF = targetSize;
            }
            else currentSizeF = targetSize;

            blinkPhase = (blinkPhase + dt * 2.2) % 1.0;

            float speedDegPerSec, sparkMult;
            if (connState == ConnState.Offline) { speedDegPerSec = 0f; sparkMult = 0f; }
            else if (cfg.Style == "blackhole")
            {
                if (expanded) { speedDegPerSec = 210f; sparkMult = 3.2f; }
                else if (swirlActive) { speedDegPerSec = 175f; sparkMult = 2.6f; }
                else if (overlayMode == OverlayMode.Transfer) { speedDegPerSec = 95f; sparkMult = 1.6f; }
                else if (connState == ConnState.Unstable) { speedDegPerSec = 14f; sparkMult = 0.35f; }
                else { speedDegPerSec = 42f; sparkMult = 1.0f; }
            }
            else
            {
                if (expanded) { speedDegPerSec = 285f; sparkMult = 1.0f; }
                else if (swirlActive) { speedDegPerSec = 240f; sparkMult = 1.0f; }
                else if (overlayMode == OverlayMode.Transfer) { speedDegPerSec = 130f; sparkMult = 1.0f; }
                else if (connState == ConnState.Unstable) { speedDegPerSec = 20f; sparkMult = 1.0f; }
                else { speedDegPerSec = 68f; sparkMult = 1.0f; }
            }
            angleDeg = (angleDeg + speedDegPerSec * (float)dt) % 360f;

            if (cfg.Style == "blackhole" && sparkMult > 0f)
            {
                for (int i = 0; i < sparks.Count; i++)
                {
                    sparks[i].AngleRad += sparks[i].AngularSpeed * sparkMult * (float)dt;
                    if (sparks[i].AngleRad > Math.PI * 2.0) sparks[i].AngleRad -= (float)(Math.PI * 2.0);
                }
            }

            if (cfg.Style == "storm" && connState != ConnState.Offline)
            {
                if (lightningLeftSec > 0) { lightningLeftSec -= dt; if (lightningLeftSec < 0) lightningLeftSec = 0; }
                else if (connState == ConnState.Online || expanded)
                {
                    lightningCooldownSec -= dt;
                    if (lightningCooldownSec <= 0)
                    {
                        TriggerLightning();
                        lightningCooldownSec = expanded ? (0.35 + rng.NextDouble() * 0.50) : (2.8 + rng.NextDouble() * 3.8);
                    }
                }
            }
            else lightningLeftSec = 0;

            if (swirlActive)
            {
                swirlElapsedSec += dt;
                if (swirlElapsedSec >= SWIRL_DURATION_SEC)
                {
                    swirlActive = false;
                    Log("ket thuc cuon file vao tam style=" + cfg.Style);
                    if (pendingSendPaths != null && pendingSendPeer != null)
                    {
                        var pr = pendingSendPeer; var ps = pendingSendPaths;
                        pendingSendPeer = null; pendingSendPaths = null;
                        SendPaths(pr, ps);
                    }
                }
            }

            if (bounceFailActive)
            {
                bounceFailElapsedSec += dt;
                if (bounceFailElapsedSec >= BOUNCE_FAIL_DURATION_SEC)
                {
                    bounceFailActive = false;
                    FlashOverlayResult(false, 1.8);
                }
            }

            if (!swirlActive && !bounceFailActive && (overlayMode == OverlayMode.Done || overlayMode == OverlayMode.Error))
            {
                statusLeftSec -= dt;
                if (statusLeftSec <= 0) { overlayMode = (sending || activeReceives > 0) ? OverlayMode.Transfer : OverlayMode.Idle; statusLeftSec = 0; }
            }

            RenderFrame();
        }

        void TriggerLightning()
        {
            lightningDurationSec = 0.20;
            lightningLeftSec = lightningDurationSec;
            lightningAngleRad = (float)(rng.NextDouble() * Math.PI * 2.0);
            lightningRadiusFrac = (float)(0.34 + rng.NextDouble() * 0.28);
            lightningHasSecond = rng.NextDouble() < 0.60;
            lightningAngle2Rad = lightningAngleRad + (float)(0.55 + rng.NextDouble() * 0.85);
            lightningRadius2Frac = (float)(0.32 + rng.NextDouble() * 0.30);
        }

        void EnsureCanvas(int sz)
        {
            if (canvasBmp != null && canvasSize == sz) return;
            if (canvasBmp != null) canvasBmp.Dispose();
            canvasBmp = new Bitmap(sz, sz, PixelFormat.Format32bppPArgb);
            canvasSize = sz;
        }

        void RenderFrame()
        {
            if (!IsHandleCreated || IsDisposed) return;
            int sz = EvenSize(currentSizeF);
            EnsureCanvas(sz);
            var wa = Screen.FromPoint(centerPt).WorkingArea;
            int winX = Math.Max(wa.Left, Math.Min(wa.Right - sz, centerPt.X - sz / 2));
            int winY = Math.Max(wa.Top, Math.Min(wa.Bottom - sz, centerPt.Y - sz / 2));

            using (var g = Graphics.FromImage(canvasBmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = (sz <= 144 && !expanded) ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float cx = sz * 0.5f, cy = sz * 0.5f, radius = sz * 0.5f;

                Bitmap tex = (cfg.Style == "blackhole") ? blackholeTex : stormTex;
                if (tex != null)
                {
                    var st = g.Save();
                    g.TranslateTransform(cx, cy); g.RotateTransform(angleDeg);
                    float half = sz * 0.99f * 0.5f;
                    float alphaMult = (expanded || hovered || swirlActive || overlayMode == OverlayMode.Transfer) ? 1.0f : 0.97f;
                    float br = (cfg.Style == "blackhole" && expanded && connState == ConnState.Online) ? 1.16f : 1.0f;
                    var destPts = new PointF[] { new PointF(-half, -half), new PointF(half, -half), new PointF(-half, half) };
                    var srcRect = new RectangleF(0, 0, tex.Width, tex.Height);

                    if (connState == ConnState.Online && br == 1.0f)
                    {
                        // Duong ve nhanh khong qua ColorMatrix de giam CPU toi da khi ranh
                        g.DrawImage(tex, destPts, srcRect, GraphicsUnit.Pixel);
                    }
                    else
                    {
                        ColorMatrix cm;
                        if (connState == ConnState.Offline)
                        {
                            float gb = 0.68f;
                            cm = new ColorMatrix(new float[][] {
                                new float[] { 0.299f * gb, 0.299f * gb, 0.299f * gb, 0, 0 },
                                new float[] { 0.587f * gb, 0.587f * gb, 0.587f * gb, 0, 0 },
                                new float[] { 0.114f * gb, 0.114f * gb, 0.114f * gb, 0, 0 },
                                new float[] { 0, 0, 0, 0.92f, 0 }, new float[] { 0, 0, 0, 0, 1 }
                            });
                        }
                        else if (connState == ConnState.Unstable)
                        {
                            float sat = 0.45f, dim = 0.88f;
                            float sr = (1 - sat) * 0.299f * dim, sg = (1 - sat) * 0.587f * dim, sb = (1 - sat) * 0.114f * dim;
                            cm = new ColorMatrix(new float[][] {
                                new float[] { sr + sat * dim, sr, sr, 0, 0 },
                                new float[] { sg, sg + sat * dim, sg, 0, 0 },
                                new float[] { sb, sb, sb + sat * dim, 0, 0 },
                                new float[] { 0, 0, 0, alphaMult, 0 }, new float[] { 0, 0, 0, 0, 1 }
                            });
                        }
                        else
                        {
                            cm = new ColorMatrix(new float[][] {
                                new float[] { br, 0, 0, 0, 0 },
                                new float[] { 0, br * 1.02f, 0, 0, 0 },
                                new float[] { 0, 0, br * 1.04f, 0, 0 },
                                new float[] { 0, 0, 0, alphaMult, 0 }, new float[] { 0, 0, 0, 0, 1 }
                            });
                        }
                        using (var ia = new ImageAttributes())
                        {
                            ia.SetColorMatrix(cm);
                            g.DrawImage(tex, destPts, srcRect, GraphicsUnit.Pixel, ia);
                        }
                    }
                    g.Restore(st);
                }

                if (cfg.Style == "blackhole" && connState != ConnState.Offline && (swirlActive || overlayMode == OverlayMode.Idle))
                    DrawOrbitSparks(g, cx, cy, radius, connState == ConnState.Unstable ? 0.38f : 1.0f);
                if (cfg.Style == "storm" && connState != ConnState.Offline && lightningLeftSec > 0 && (swirlActive || overlayMode == OverlayMode.Idle))
                    DrawInCloudLightning(g, cx, cy, radius);

                if (connState == ConnState.Offline)
                {
                    float ringPad = Math.Max(3.0f, sz * 0.045f);
                    using (var rp = new Pen(Color.FromArgb(190, 239, 68, 68), Math.Max(2.0f, sz * 0.026f)))
                        g.DrawEllipse(rp, ringPad, ringPad, sz - ringPad * 2f, sz - ringPad * 2f);
                    float slashR = radius * 0.72f;
                    using (var bgSlash = new Pen(Color.FromArgb(180, 15, 23, 42), Math.Max(6.5f, sz * 0.095f)))
                    using (var redSlash = new Pen(Color.FromArgb(245, 239, 68, 68), Math.Max(3.8f, sz * 0.056f)))
                    {
                        bgSlash.StartCap = LineCap.Round; bgSlash.EndCap = LineCap.Round;
                        redSlash.StartCap = LineCap.Round; redSlash.EndCap = LineCap.Round;
                        g.DrawLine(bgSlash, cx - slashR, cy - slashR, cx + slashR, cy + slashR);
                        g.DrawLine(redSlash, cx - slashR, cy - slashR, cx + slashR, cy + slashR);
                    }
                }

                if (bounceFailActive) DrawBounceFailFile(g, cx, cy, radius);
                else if (swirlActive) DrawSwirlFile(g, cx, cy, radius);
                else if (overlayMode == OverlayMode.Transfer) DrawTransferOverlay(g, cx, cy, radius);
                else if (overlayMode == OverlayMode.Done) DrawDoneOverlay(g, cx, cy, radius);
                else if (overlayMode == OverlayMode.Error) DrawErrorOverlay(g, cx, cy, radius);
                else if (unread > 0) DrawBadge(g, sz);

                if (overlayMode == OverlayMode.Idle && !swirlActive && !bounceFailActive)
                {
                    if (connState == ConnState.Unstable) DrawConnBadgeUnstable(g, sz);
                    else if (connState == ConnState.Offline) DrawConnBadgeOffline(g, sz);
                }
            }

            bool isIdleVisual = !hovered && !expanded && !swirlActive && !bounceFailActive && !pulseActive &&
                                overlayMode == OverlayMode.Idle && !satellitesShown &&
                                (notifPanel == null || !notifPanel.Visible) &&
                                (transferPanel == null || !transferPanel.Visible);
            byte winAlpha = isIdleVisual
                ? (byte)Math.Round(255.0 * Math.Max(50, Math.Min(100, cfg.IdleOpacity)) / 100.0)
                : (byte)255;
            Win32.PushBitmap(Handle, canvasBmp, winX, winY, winAlpha);
            if (lastWinX != winX || lastWinY != winY || lastWinSz != sz)
            {
                lastWinX = winX; lastWinY = winY; lastWinSz = sz;
                SetBounds(winX, winY, sz, sz, BoundsSpecified.All);
            }
        }

        void DrawConnBadgeUnstable(Graphics g, int sz)
        {
            float scale = Math.Max(0.95f, Math.Min(1.55f, sz / 76f));
            float d = 19f * scale, x = sz - d - 2f, y = sz - d - 2f;
            int a = (int)Math.Round(255 * (0.48 + 0.52 * (0.5 + 0.5 * Math.Sin(blinkPhase * Math.PI * 2.0))));
            using (var fill = new SolidBrush(Color.FromArgb(a, 245, 158, 11)))
            using (var edge = new Pen(Color.FromArgb(Math.Min(255, a + 40), 255, 255, 255), Math.Max(1.5f, 1.7f * scale)))
            using (var f = new Font("Segoe UI", 10.2f * scale, FontStyle.Bold))
            using (var br = new SolidBrush(Color.FromArgb(a, 15, 23, 42)))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillEllipse(fill, x, y, d, d); g.DrawEllipse(edge, x, y, d, d);
                g.DrawString("!", f, br, new RectangleF(x, y + 0.5f, d, d), fmt);
            }
        }

        void DrawConnBadgeOffline(Graphics g, int sz)
        {
            float scale = Math.Max(0.95f, Math.Min(1.55f, sz / 76f));
            float d = 20f * scale, x = sz - d - 2f, y = sz - d - 2f, pad = d * 0.30f;
            using (var fill = new SolidBrush(Color.FromArgb(255, 220, 38, 38)))
            using (var edge = new Pen(Color.White, Math.Max(1.5f, 1.7f * scale)))
            using (var xp = new Pen(Color.White, Math.Max(1.9f, 2.2f * scale)))
            {
                xp.StartCap = LineCap.Round; xp.EndCap = LineCap.Round;
                g.FillEllipse(fill, x, y, d, d); g.DrawEllipse(edge, x, y, d, d);
                g.DrawLine(xp, x + pad, y + pad, x + d - pad, y + d - pad);
                g.DrawLine(xp, x + d - pad, y + pad, x + pad, y + d - pad);
            }
        }

        void DrawBounceFailFile(Graphics g, float cx, float cy, float radius)
        {
            double t = Math.Min(1.0, bounceFailElapsedSec / BOUNCE_FAIL_DURATION_SEC);
            float dist = t < 0.32 ? (float)(radius * 0.22 * (t / 0.32)) : (float)(radius * (0.22 + 0.56 * (1.0 - Math.Pow(1.0 - (t - 0.32) / 0.68, 3))));
            float ang = -0.85f + (float)(Math.Sin(t * Math.PI * 5.0) * 0.14 * (1.0 - t));
            float fx = cx + (float)Math.Cos(ang) * dist, fy = cy + (float)Math.Sin(ang) * dist;
            float scale = (float)(1.05 - 0.18 * t);
            int alpha = (int)Math.Max(0, Math.Min(255, 255 * (1.0 - Math.Pow(Math.Max(0.0, t - 0.55) / 0.45, 2.0))));
            if (t > 0.18 && t < 0.78)
            {
                double rt = (t - 0.18) / 0.60;
                float rr = radius * (float)(0.25 + 0.65 * rt);
                using (var rp = new Pen(Color.FromArgb((int)(220 * (1.0 - rt)), 239, 68, 68), Math.Max(2.5f, radius * 0.08f * (float)(1.0 - 0.6 * rt))))
                    g.DrawEllipse(rp, cx - rr, cy - rr, rr * 2f, rr * 2f);
            }
            float w = radius * 0.44f * scale, h = radius * 0.54f * scale;
            var st = g.Save();
            g.TranslateTransform(fx, fy); g.RotateTransform((float)(Math.Sin(t * Math.PI * 4.0) * 18.0));
            using (var fill = new SolidBrush(Color.FromArgb(alpha, 254, 242, 242)))
            using (var edge = new Pen(Color.FromArgb(alpha, 220, 38, 38), Math.Max(1.4f, 2.0f * scale)))
            using (var xPen = new Pen(Color.FromArgb(alpha, 220, 38, 38), Math.Max(1.8f, 2.4f * scale)))
            {
                xPen.StartCap = LineCap.Round; xPen.EndCap = LineCap.Round;
                float x0 = -w / 2f, y0 = -h / 2f, corner = w * 0.30f;
                var pts = new PointF[] { new PointF(x0, y0), new PointF(x0 + w - corner, y0), new PointF(x0 + w, y0 + corner), new PointF(x0 + w, y0 + h), new PointF(x0, y0 + h) };
                g.FillPolygon(fill, pts); g.DrawPolygon(edge, pts);
                g.DrawLine(xPen, -w * 0.22f, -h * 0.14f, w * 0.22f, h * 0.26f);
                g.DrawLine(xPen, w * 0.22f, -h * 0.14f, -w * 0.22f, h * 0.26f);
            }
            g.Restore(st);
        }

        void DrawOrbitSparks(Graphics g, float cx, float cy, float radius, float alphaScale)
        {
            float alphaBoost = (expanded ? 1.0f : 0.85f) * alphaScale;
            for (int i = 0; i < sparks.Count; i++)
            {
                var sp = sparks[i];
                float rPx = sp.RadiusFrac * radius;
                using (var tailPen = new Pen(Color.FromArgb((int)(125 * alphaBoost), sp.Col.R, sp.Col.G, sp.Col.B), Math.Max(1.0f, sp.SizeFrac * radius * 0.75f)))
                {
                    tailPen.StartCap = LineCap.Round; tailPen.EndCap = LineCap.Round;
                    g.DrawArc(tailPen, cx - rPx, cy - rPx, rPx * 2f, rPx * 2f, (float)((sp.AngleRad - sp.TailRad) * 180.0 / Math.PI), (float)(sp.TailRad * 180.0 / Math.PI));
                }
                float d = Math.Max(1.8f, sp.SizeFrac * radius * 1.6f);
                using (var br = new SolidBrush(Color.FromArgb((int)(235 * alphaBoost), 255, 255, 255)))
                    g.FillEllipse(br, cx + (float)Math.Cos(sp.AngleRad) * rPx - d * 0.5f, cy + (float)Math.Sin(sp.AngleRad) * rPx - d * 0.5f, d, d);
            }
        }

        void DrawInCloudLightning(Graphics g, float cx, float cy, float radius)
        {
            double frac = lightningLeftSec / lightningDurationSec;
            // Loe nhe an trong may ~0.2s roi tat, khong ve tia vang lo ra ngoai
            double pulse = Math.Sin(frac * Math.PI);
            if (frac > 0.38 && frac < 0.56) pulse *= 0.42;
            if (pulse <= 0.04) return;
            var st = g.Save();
            using (var clip = new GraphicsPath())
            {
                float outerR = radius * 0.84f;
                float innerR = radius * 0.18f;
                clip.AddEllipse(cx - outerR, cy - outerR, outerR * 2f, outerR * 2f);
                clip.AddEllipse(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
                g.SetClip(clip, CombineMode.Intersect);
            }
            DrawSoftCloudGlow(g, cx, cy, radius, lightningAngleRad, Math.Min(0.46f, lightningRadiusFrac), radius * (expanded ? 0.34f : 0.30f), pulse);
            if (lightningHasSecond)
                DrawSoftCloudGlow(g, cx, cy, radius, lightningAngle2Rad, Math.Min(0.44f, lightningRadius2Frac), radius * 0.24f, pulse * 0.68);
            g.Restore(st);
        }

        static void DrawSoftCloudGlow(Graphics g, float cx, float cy, float radius, float ang, float rFrac, float glowR, double pulse)
        {
            float gx = cx + (float)Math.Cos(ang) * radius * rFrac;
            float gy = cy + (float)Math.Sin(ang) * radius * rFrac;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(gx - glowR, gy - glowR, glowR * 2f, glowR * 2f);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = Color.FromArgb((int)Math.Min(195, 190 * pulse), 226, 238, 255);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, 148, 184, 248) };
                    g.FillEllipse(pgb, gx - glowR, gy - glowR, glowR * 2f, glowR * 2f);
                }
            }
        }

        void DrawSwirlFile(Graphics g, float cx, float cy, float radius)
        {
            double t = Math.Min(1.0, swirlElapsedSec / SWIRL_DURATION_SEC);
            var trailPts = new List<PointF>();
            double tStart = Math.Max(0.0, t - 0.30);
            for (int i = 0; i <= 14; i++)
            {
                double tt = tStart + (t - tStart) * (i / 14.0);
                double dd = radius * 0.78f * (1.0 - tt * tt);
                double aa = tt * Math.PI * 3.5 - 0.85;
                trailPts.Add(new PointF(cx + (float)(Math.Cos(aa) * dd), cy + (float)(Math.Sin(aa) * dd)));
            }
            if (trailPts.Count >= 2)
            {
                int ta = (int)Math.Max(0, Math.Min(190, 190 * (1.0 - t * 0.75)));
                Color tc = (cfg.Style == "blackhole") ? Color.FromArgb(ta, 250, 214, 155) : Color.FromArgb(ta, 186, 230, 255);
                using (var tp = new Pen(tc, Math.Max(2.0f, radius * 0.075f * (float)(1.0 - 0.65 * t))))
                { tp.StartCap = LineCap.Round; tp.EndCap = LineCap.Round; g.DrawLines(tp, trailPts.ToArray()); }
            }
            float dist = radius * 0.78f * (float)(1.0 - t * t);
            float ang = (float)(t * Math.PI * 3.5 - 0.85);
            float scale = (float)(1.05 - 0.90 * t);
            int alpha = (int)Math.Max(0, Math.Min(255, 255 * (1.0 - Math.Pow(t, 2.2))));
            float w = radius * 0.44f * scale, h = radius * 0.54f * scale;
            var st = g.Save();
            g.TranslateTransform(cx + (float)Math.Cos(ang) * dist, cy + (float)Math.Sin(ang) * dist);
            g.RotateTransform((float)(t * 580.0));
            using (var glow = new SolidBrush(Color.FromArgb(alpha / 3, 255, 255, 255)))
            using (var fill = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
            using (var edge = new Pen(Color.FromArgb(alpha, 51, 65, 85), Math.Max(1.0f, 1.5f * scale)))
            using (var fold = new SolidBrush(Color.FromArgb(alpha, 148, 163, 184)))
            using (var lp = new Pen(Color.FromArgb(alpha, 100, 116, 139), Math.Max(0.8f, 1.2f * scale)))
            {
                g.FillEllipse(glow, -w * 0.85f, -h * 0.75f, w * 1.7f, h * 1.5f);
                float x0 = -w / 2f, y0 = -h / 2f, corner = w * 0.30f;
                var pts = new PointF[] { new PointF(x0, y0), new PointF(x0 + w - corner, y0), new PointF(x0 + w, y0 + corner), new PointF(x0 + w, y0 + h), new PointF(x0, y0 + h) };
                g.FillPolygon(fill, pts); g.DrawPolygon(edge, pts);
                g.FillPolygon(fold, new PointF[] { new PointF(x0 + w - corner, y0), new PointF(x0 + w - corner, y0 + corner), new PointF(x0 + w, y0 + corner) });
                g.DrawLine(lp, x0 + w * 0.18f, y0 + h * 0.50f, x0 + w * 0.80f, y0 + h * 0.50f);
                g.DrawLine(lp, x0 + w * 0.18f, y0 + h * 0.70f, x0 + w * 0.68f, y0 + h * 0.70f);
            }
            g.Restore(st);
        }

        void DrawTransferOverlay(Graphics g, float cx, float cy, float radius)
        {
            float scrimR = radius * 0.70f;
            using (var scrim = new SolidBrush(Color.FromArgb(185, 10, 15, 28))) g.FillEllipse(scrim, cx - scrimR, cy - scrimR, scrimR * 2f, scrimR * 2f);
            float ringR = radius * 0.75f, stroke = Math.Max(3.0f, radius * 0.105f);
            Color arcCol = (transferDir == "send" ? Color.FromArgb(245, 16, 185, 129) : Color.FromArgb(245, 56, 189, 248));
            using (var trackPen = new Pen(Color.FromArgb(95, 255, 255, 255), stroke))
            using (var arcPen = new Pen(arcCol, stroke))
            {
                arcPen.StartCap = LineCap.Round; arcPen.EndCap = LineCap.Round;
                var rr = new RectangleF(cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                g.DrawEllipse(trackPen, rr);
                g.DrawArc(arcPen, rr, -90f, Math.Max(6f, 360f * Math.Max(0, Math.Min(100, transferPct)) / 100f));
            }
            float scale = (radius * 2f) / 72f;
            bool showThirdLine = (radius * 2f >= 94f) && (transferSpeedBps > 1.0 || transferEtaSec >= 0);
            using (var pctFont = new Font("Segoe UI", (showThirdLine ? 11.4f : 12.2f) * scale, FontStyle.Bold))
            using (var subFont = new Font("Segoe UI", (showThirdLine ? 7.0f : 7.8f) * scale, FontStyle.Regular))
            using (var spdFont = new Font("Segoe UI", 6.1f * scale, FontStyle.Regular))
            using (var white = new SolidBrush(Color.White))
            using (var subBr = new SolidBrush(Color.FromArgb(230, 226, 232, 240)))
            using (var spdBr = new SolidBrush(Color.FromArgb(225, 186, 230, 253)))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                if (showThirdLine)
                {
                    g.DrawString(Math.Max(0, Math.Min(100, transferPct)) + "%", pctFont, white, new RectangleF(cx - scrimR, cy - 18f * scale, scrimR * 2f, 18f * scale), fmt);
                    g.DrawString((transferDir == "send" ? L.T("send ", "gửi ") : L.T("recv ", "nhận ")) + transferIndex + "/" + transferTotal, subFont, subBr, new RectangleF(cx - scrimR, cy - 1f * scale, scrimR * 2f, 13f * scale), fmt);
                    string sp = FormatSpeed(transferSpeedBps);
                    string eta = FormatEta(transferEtaSec);
                    string line3 = sp + (sp.Length > 0 && eta.Length > 0 ? " · " : "") + eta;
                    if (line3.Length > 0)
                        g.DrawString(line3, spdFont, spdBr, new RectangleF(cx - scrimR, cy + 10.5f * scale, scrimR * 2f, 12f * scale), fmt);
                }
                else
                {
                    g.DrawString(Math.Max(0, Math.Min(100, transferPct)) + "%", pctFont, white, new RectangleF(cx - scrimR, cy - 15f * scale, scrimR * 2f, 20f * scale), fmt);
                    g.DrawString((transferDir == "send" ? L.T("send ", "gửi ") : L.T("recv ", "nhận ")) + transferIndex + "/" + transferTotal, subFont, subBr, new RectangleF(cx - scrimR, cy + 4f * scale, scrimR * 2f, 15f * scale), fmt);
                }
            }
        }

        void DrawDoneOverlay(Graphics g, float cx, float cy, float radius)
        {
            float scrimR = radius * 0.64f;
            using (var fill = new SolidBrush(Color.FromArgb(230, 16, 185, 129)))
            using (var ring = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(1.8f, radius * 0.055f)))
            using (var pen = new Pen(Color.White, Math.Max(3.0f, radius * 0.11f)))
            {
                g.FillEllipse(fill, cx - scrimR, cy - scrimR, scrimR * 2f, scrimR * 2f); g.DrawEllipse(ring, cx - scrimR, cy - scrimR, scrimR * 2f, scrimR * 2f);
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new PointF[] { new PointF(cx - scrimR * 0.42f, cy + scrimR * 0.02f), new PointF(cx - scrimR * 0.10f, cy + scrimR * 0.34f), new PointF(cx + scrimR * 0.46f, cy - scrimR * 0.30f) });
            }
        }

        void DrawErrorOverlay(Graphics g, float cx, float cy, float radius)
        {
            float scrimR = radius * 0.64f;
            using (var fill = new SolidBrush(Color.FromArgb(230, 220, 38, 38)))
            using (var ring = new Pen(Color.FromArgb(235, 254, 226, 226), Math.Max(1.8f, radius * 0.06f)))
            using (var pen = new Pen(Color.White, Math.Max(3.0f, radius * 0.12f)))
            using (var dot = new SolidBrush(Color.White))
            {
                g.FillEllipse(fill, cx - scrimR, cy - scrimR, scrimR * 2f, scrimR * 2f); g.DrawEllipse(ring, cx - scrimR, cy - scrimR, scrimR * 2f, scrimR * 2f);
                pen.StartCap = LineCap.Round; g.DrawLine(pen, cx, cy - scrimR * 0.42f, cx, cy + scrimR * 0.12f);
                float dotR = Math.Max(2.0f, radius * 0.072f); g.FillEllipse(dot, cx - dotR, cy + scrimR * 0.36f - dotR, dotR * 2f, dotR * 2f);
            }
        }

        void DrawBadge(Graphics g, int sz)
        {
            float scale = Math.Max(1.0f, Math.Min(1.55f, sz / 76f));
            string text = unread > 99 ? "99+" : unread.ToString();
            float d = (text.Length >= 3 ? 21f : (unread >= 10 ? 19f : 17.5f)) * scale;
            var r = new RectangleF(sz - d - 2f, 2f, d, d);
            using (var fill = new SolidBrush(Color.FromArgb(255, 229, 38, 38)))
            using (var edge = new Pen(Color.FromArgb(255, 255, 255, 255), Math.Max(1.5f, 1.7f * scale)))
            using (var font = new Font("Segoe UI", (text.Length >= 3 ? 6.8f : (unread >= 10 ? 8.4f : 9.4f)) * scale, FontStyle.Bold))
            using (var brush = new SolidBrush(Color.White))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            { g.FillEllipse(fill, r); g.DrawEllipse(edge, r); g.DrawString(text, font, brush, r, fmt); }
        }

        void SetTransferState(string dir, int pct, int index, int total, double speedBps = 0.0, double etaSec = -1.0)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => {
                overlayMode = OverlayMode.Transfer; transferDir = dir;
                transferPct = Math.Max(0, Math.Min(100, pct));
                transferIndex = Math.Max(1, index); transferTotal = Math.Max(transferIndex, total);
                transferSpeedBps = speedBps;
                transferEtaSec = etaSec;
                UpdateStatusPill();
                RenderFrame();
            })); } catch { }
        }
        void FlashOverlayResult(bool success, double secs = 0)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => {
                overlayMode = success ? OverlayMode.Done : OverlayMode.Error;
                transferSpeedBps = 0.0; transferEtaSec = -1.0;
                statusLeftSec = secs > 0 ? secs : (success ? 1.2 : 2.2);
                UpdateStatusPill();
                RenderFrame();
            })); } catch { }
        }

        // ---- Keo tha di chuyen & click mo bang thong bao ----
        void OnMouseDown(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            mouseDownLeft = true; dragMoved = false; downScreen = PointToScreen(e.Location);
            if (!cfg.Locked) { dragging = true; dragStart = e.Location; }
        }
        void OnMouseMove(object s, MouseEventArgs e)
        {
            if (!mouseDownLeft) return;
            var p = PointToScreen(e.Location);
            if (Math.Abs(p.X - downScreen.X) > 4 || Math.Abs(p.Y - downScreen.Y) > 4) dragMoved = true;
            if (!dragging || !dragMoved) return;
            centerPt = ClampCenter(new Point(p.X - dragStart.X + Width / 2, p.Y - dragStart.Y + Height / 2), baseSize);
            RenderFrame();
        }
        void OnMouseUp(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !mouseDownLeft) return;
            mouseDownLeft = false; bool wasDragging = dragging; dragging = false;
            if (!dragMoved)
            {
                if (HasActiveOrQueuedTransfers()) ToggleTransferPanel();
                else ToggleNotifPanel();
                return;
            }
            if (wasDragging) { centerPt = ClampCenter(centerPt, baseSize); cfg.X = centerPt.X - baseSize / 2; cfg.Y = centerPt.Y - baseSize / 2; cfg.Save(); }
        }

        void OnDragEnter(object s, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.None; return; }
            e.Effect = DragDropEffects.Copy;
            satHideTimer.Stop();
            ShowSatellitesIfMulti();
            if (connState != ConnState.Offline) Expand();
        }
        void OnDragOver(object s, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effect = DragDropEffects.Copy;
            satHideTimer.Stop();
        }
        void OnFormDragDrop(object s, DragEventArgs e)
        {
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            HideSatellites();
            Collapse();
            if (paths == null || paths.Length == 0) return;
            var all = SnapshotPeers();
            if (all.Count == 0) { StartSendFlow(null, paths); return; }
            if (all.Count == 1) { StartSendFlow(all[0], paths); return; }
            // Tu 3 may tro len: khong co may mac dinh, nhac chon ve tinh
            Log("tha vao dao chinh khi co nhieu may (" + all.Count + ") -> bo qua, can chon ve tinh");
            hintPillText = L.T("Drop on a target satellite", "Chọn vệ tinh máy đích");
            hintPillLeftSec = 2.4;
            UpdateStatusPill();
            RenderFrame();
        }

        void StartSendFlow(PeerInfo peer, string[] paths)
        {
            UpdateConnState();
            var st = ConnStateOf(peer);
            string targetName = peer == null ? "" : DisplayNameOf(peer);
            if (peer == null || st == ConnState.Offline)
            {
                var names = new List<string>();
                bool singleFolder = paths.Length == 1 && Directory.Exists(paths[0].TrimEnd('\\', '/'));
                foreach (var p in paths) names.Add(Path.GetFileName(p.TrimEnd('\\', '/')));
                string summary = FormatSummary(names);
                string title = singleFolder
                    ? L.T("Could not send folder: " + names[0], "Không gửi được thư mục: " + names[0])
                    : L.T("Could not send: " + summary, "Không gửi được: " + summary);
                string reason = peer == null
                    ? L.T("No active destination device found", "Chưa tìm thấy máy đích nào đang hoạt động")
                    : L.T("Cannot connect to " + targetName + " (device is offline)", "Không kết nối được tới " + targetName + " (máy đích ngoại tuyến)");
                bounceFailActive = true; bounceFailElapsedSec = 0; overlayMode = OverlayMode.Idle;
                renderTimer.Interval = ACTIVE_TICK_MS;
                Log("gui bi chan (offline): " + summary + " -> " + (peer == null ? "(none)" : targetName));
                AddNotification("error", title, reason, "", targetName,
                    names.Count > 1 ? string.Join("\n", names.ToArray()) : "");
                RenderFrame();
                return;
            }
            pendingSendPeer = peer;
            pendingSendPaths = paths;
            swirlActive = true; swirlElapsedSec = 0; overlayMode = OverlayMode.Idle;
            renderTimer.Interval = ACTIVE_TICK_MS;
            Log("bat dau cuon file vao tam style=" + cfg.Style + " target=" + targetName + " count=" + paths.Length);
            RenderFrame();
        }

        void Expand()
        {
            if (expanded || connState == ConnState.Offline) return;
            if (notifPanel != null && notifPanel.Visible) notifPanel.Hide();
            if (transferPanel != null && transferPanel.Visible) transferPanel.Hide();
            if (statusPill != null && statusPill.Visible) statusPill.Hide();
            expanded = true; renderTimer.Interval = ACTIVE_TICK_MS;
            Log("drag hover expand style=" + cfg.Style + " scale=" + cfg.Scale + " center=" + centerPt.X + "," + centerPt.Y);
        }
        void Collapse()
        {
            if (!expanded) return;
            expanded = false;
            Log("drag hover collapse style=" + cfg.Style + " scale=" + cfg.Scale + " center=" + centerPt.X + "," + centerPt.Y);
        }

        List<TransferEntry> BuildTransferBatch(string[] paths, out int folderCount, out int fileCount, out int emptyDirCount, out long totalBytes)
        {
            var entries = new List<TransferEntry>();
            folderCount = 0; fileCount = 0; emptyDirCount = 0; totalBytes = 0;
            foreach (var raw in paths)
            {
                string p = raw.TrimEnd('\\', '/');
                if (Directory.Exists(p))
                {
                    folderCount++;
                    string rootName = Path.GetFileName(p);
                    CollectDirRecursive(p, rootName, rootName, entries, ref fileCount, ref emptyDirCount, ref totalBytes);
                }
                else if (File.Exists(p))
                {
                    long len = new FileInfo(p).Length;
                    fileCount++; totalBytes += len;
                    entries.Add(new TransferEntry { IsDir = false, FullPath = p, RelPath = "", RootName = Path.GetFileName(p), Size = len });
                }
            }
            // Sap xep file le len truoc thu muc de ben nhan bao du thong bao khi tron file + thu muc
            entries.Sort((a, b) =>
            {
                int ea = string.IsNullOrEmpty(a.RelPath) ? 0 : 1;
                int eb = string.IsNullOrEmpty(b.RelPath) ? 0 : 1;
                return ea.CompareTo(eb);
            });
            return entries;
        }

        void CollectDirRecursive(string dirPath, string relBase, string rootName, List<TransferEntry> entries,
            ref int fileCount, ref int emptyDirCount, ref long totalBytes)
        {
            string[] files = new string[0], dirs = new string[0];
            try { files = Directory.GetFiles(dirPath); } catch { }
            try { dirs = Directory.GetDirectories(dirPath); } catch { }
            if (files.Length == 0 && dirs.Length == 0)
            {
                emptyDirCount++;
                entries.Add(new TransferEntry { IsDir = true, FullPath = dirPath, RelPath = relBase.Replace('\\', '/'), RootName = rootName, Size = 0 });
                return;
            }
            foreach (var f in files)
            {
                long len = new FileInfo(f).Length;
                fileCount++; totalBytes += len;
                entries.Add(new TransferEntry {
                    IsDir = false, FullPath = f,
                    RelPath = (relBase + "/" + Path.GetFileName(f)).Replace('\\', '/'),
                    RootName = rootName, Size = len
                });
            }
            foreach (var d in dirs)
            {
                CollectDirRecursive(d, relBase + "/" + Path.GetFileName(d), rootName, entries, ref fileCount, ref emptyDirCount, ref totalBytes);
            }
        }

        // ---- Hang doi gui file, Cancel/Retry & Panel quan ly truc tiep ----
        bool HasActiveOrQueuedTransfers()
        {
            lock (jobsLock)
            {
                if (sending || activeReceives > 0 || sendQueue.Count > 0) return true;
                for (int i = 0; i < activeJobs.Count; i++)
                    if (activeJobs[i].Status == ItemStatus.Active || activeJobs[i].Status == ItemStatus.Queued)
                        return true;
                return false;
            }
        }

        int QueuedSendCount()
        {
            lock (jobsLock) return sendQueue.Count;
        }

        int ActiveJobCount()
        {
            lock (jobsLock)
            {
                int c = 0;
                for (int i = 0; i < activeJobs.Count; i++)
                    if (activeJobs[i].Status == ItemStatus.Active || activeJobs[i].Status == ItemStatus.Queued) c++;
                return c;
            }
        }

        void MarkTransferUiDirty()
        {
            Interlocked.Increment(ref transferUiVersion);
        }

        void PruneFinishedJobsLocked()
        {
            int finished = 0;
            for (int i = activeJobs.Count - 1; i >= 0; i--)
            {
                var j = activeJobs[i];
                if (j.Status == ItemStatus.Done || j.Status == ItemStatus.Failed || j.Status == ItemStatus.Cancelled)
                {
                    finished++;
                    if (finished > 12) activeJobs.RemoveAt(i);
                }
            }
        }

        void SendPaths(PeerInfo peer, string[] paths)
        {
            EnqueueSendJob(peer, paths, null);
        }

        void EnqueueSendJob(PeerInfo peer, string[] paths, List<TransferEntry> prebuiltEntries)
        {
            if (peer == null) return;
            List<TransferEntry> entries;
            int folderCount = 0, fileCount = 0, emptyDirCount = 0;
            long totalBytes = 0;
            if (prebuiltEntries != null && prebuiltEntries.Count > 0)
            {
                entries = prebuiltEntries;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].IsDir) emptyDirCount++;
                    else { fileCount++; totalBytes += entries[i].Size; }
                }
            }
            else
            {
                if (paths == null || paths.Length == 0) return;
                entries = BuildTransferBatch(paths, out folderCount, out fileCount, out emptyDirCount, out totalBytes);
            }
            if (entries.Count == 0) return;

            var job = new TransferJob
            {
                Direction = "send",
                BatchId = Guid.NewGuid().ToString("N").Substring(0, 8),
                PeerId = peer.Id,
                PeerName = DisplayNameOf(peer),
                PeerHost = peer.Host,
                PeerPort = peer.Port,
                PeerSupportsV2 = peer.SupportsV2,
                Encrypted = HasPeerKey(peer.Id),
                OriginalPaths = paths != null ? (string[])paths.Clone() : new string[0],
                TotalBytes = totalBytes,
                Status = ItemStatus.Queued
            };
            for (int i = 0; i < entries.Count; i++)
            {
                var en = entries[i];
                string disp = string.IsNullOrEmpty(en.RelPath) ? Path.GetFileName(en.FullPath) : en.RelPath;
                job.Items.Add(new TransferItemState
                {
                    Entry = en,
                    DisplayName = disp,
                    TotalBytes = en.IsDir ? 0 : en.Size,
                    SourcePath = en.FullPath,
                    IsDir = en.IsDir,
                    Status = ItemStatus.Queued
                });
            }

            int queuedCount;
            bool wasBusy;
            lock (jobsLock)
            {
                wasBusy = sending || sendQueue.Count > 0;
                activeJobs.Insert(0, job);
                PruneFinishedJobsLocked();
                sendQueue.Enqueue(job);
                queuedCount = sendQueue.Count;
            }
            MarkTransferUiDirty();
            sendQueueSignal.Set();
            Log("dua vao hang doi gui job=" + job.JobId + " target=" + job.PeerName + " items=" + job.Items.Count + " bytes=" + job.TotalBytes + " enc=" + job.Encrypted + " queued=" + queuedCount);

            if (wasBusy)
            {
                hintPillText = L.T("Added to queue (" + queuedCount + ")", "Đã thêm vào hàng đợi (" + queuedCount + ")");
                hintPillLeftSec = 2.0;
                try { BeginInvoke((Action)(() => UpdateStatusPill())); } catch { }
            }
        }

        void SendWorkerLoop()
        {
            while (!appClosing)
            {
                TransferJob job = null;
                lock (jobsLock)
                {
                    if (sendQueue.Count > 0) job = sendQueue.Dequeue();
                }
                if (job == null)
                {
                    sendQueueSignal.WaitOne(500);
                    continue;
                }
                if (job.CancelRequested)
                {
                    lock (jobsLock)
                    {
                        for (int i = 0; i < job.Items.Count; i++)
                            if (job.Items[i].Status == ItemStatus.Queued || job.Items[i].Status == ItemStatus.Active)
                                job.Items[i].Status = ItemStatus.Cancelled;
                        job.Status = ItemStatus.Cancelled;
                        job.FinishedAt = DateTime.Now;
                    }
                    MarkTransferUiDirty();
                    continue;
                }
                ExecuteSendJob(job);
            }
        }

        void ExecuteSendJob(TransferJob job)
        {
            PeerInfo peer = null;
            lock (peerLock) peersById.TryGetValue(job.PeerId, out peer);
            string host = peer != null ? peer.Host : job.PeerHost;
            int port = peer != null ? peer.Port : job.PeerPort;
            string targetName = peer != null ? DisplayNameOf(peer) : job.PeerName;
            byte[] peerKey = GetPeerKey(job.PeerId);
            int timeoutMs = (peer != null && ConnStateOf(peer) == ConnState.Unstable) ? 3500 : 8000;

            job.PeerHost = host;
            job.PeerPort = port;
            job.PeerName = targetName;
            job.Encrypted = true;
            job.Status = ItemStatus.Active;
            sending = true;
            MarkTransferUiDirty();

            if (peerKey == null)
            {
                string reason = L.T("Device is not paired with encryption — pair with a 6-digit code first", "Máy đích chưa ghép đôi mã hóa — hãy ghép đôi bằng mã 6 số trước");
                for (int i = 0; i < job.Items.Count; i++)
                {
                    job.Items[i].Status = ItemStatus.Failed;
                    job.Items[i].ErrorReason = reason;
                }
                job.Status = ItemStatus.Failed;
                job.FinishedAt = DateTime.Now;
                sending = false;
                MarkTransferUiDirty();
                FlashOverlayResult(false);
                PlayNotifSound(true);
                AddNotification("error", L.T("Could not send to " + targetName, "Không gửi được tới " + targetName), reason, "", targetName);
                return;
            }

            var meter = new SpeedMeter();
            meter.Reset();
            long batchDone = 0;
            int lastPct = -1;
            long lastUiMs = 0;
            SetTransferState("send", 0, 1, Math.Max(1, job.Items.Count), 0, -1);

            int ok = 0, fail = 0, cancelled = 0;
            var okList = new List<string>();
            var failList = new List<string>();
            var retryPaths = new List<string>();
            string firstReason = "";
            int emptyDirCount = 0;
            int fileCount = 0;

            TcpClient client = null;
            NetworkStream ns = null;
            EncryptedChannel encCh = null;
            bool connReady = false;

            Action closeConn = () => {
                job.ActiveClient = null;
                if (ns != null) { try { ns.Dispose(); } catch { } ns = null; }
                if (client != null) { try { client.Close(); } catch { } client = null; }
                encCh = null;
                connReady = false;
            };

            try
            {
                for (int i = 0; i < job.Items.Count; i++)
                {
                    var item = job.Items[i];
                    int idx = i + 1;
                    if (job.CancelRequested || item.CancelRequested)
                    {
                        item.Status = ItemStatus.Cancelled;
                        item.ErrorReason = L.T("Cancelled", "Đã hủy");
                        cancelled++;
                        if (!item.IsDir && !string.IsNullOrEmpty(item.SourcePath)) retryPaths.Add(item.SourcePath);
                        MarkTransferUiDirty();
                        continue;
                    }

                    if (item.IsDir) emptyDirCount++; else fileCount++;
                    item.Status = ItemStatus.Active;
                    MarkTransferUiDirty();

                    try
                    {
                        if (!connReady)
                        {
                            client = Net.ConnectWithTimeout(host, port, timeoutMs);
                            job.ActiveClient = client;
                            ns = client.GetStream();
                            encCh = Net.ClientHandshakeV2Encrypted(ns, cfg.MachineId, cfg.Name, peerKey);
                            job.Encrypted = true;
                            connReady = true;
                        }

                        long itemStartDone = batchDone;
                        Action<long> onDelta = delta => {
                            item.BytesDone += delta;
                            batchDone += delta;
                            job.BytesDone = batchDone;
                            long ms = Environment.TickCount;
                            int pct = job.TotalBytes > 0 ? (int)Math.Round(batchDone * 100.0 / job.TotalBytes) : 100;
                            if (pct != lastPct || unchecked(ms - lastUiMs) >= 120)
                            {
                                double eta;
                                double bps = meter.Update(batchDone, job.TotalBytes, out eta);
                                job.SpeedBytesPerSec = bps;
                                job.EtaSeconds = eta;
                                lastPct = pct; lastUiMs = ms;
                                SetTransferState("send", pct, idx, job.Items.Count, bps, eta);
                            }
                        };
                        Func<bool> checkCancel = () => job.CancelRequested || item.CancelRequested;
                        Action<long> onResume = off => {
                            Log("tiep tuc (resume) muc: " + item.DisplayName + " tu " + FormatBytes(off));
                        };

                        string ack = Net.SendEntryEncrypted(encCh, ns, item.Entry, cfg.Name, cfg.MachineId, job.BatchId, idx, job.Items.Count, checkCancel, onDelta, onResume);

                        if (!item.IsDir && item.BytesDone < item.TotalBytes)
                        {
                            item.BytesDone = item.TotalBytes;
                            batchDone = itemStartDone + item.TotalBytes;
                            job.BytesDone = batchDone;
                            double eta;
                            job.SpeedBytesPerSec = meter.Update(batchDone, job.TotalBytes, out eta);
                            job.EtaSeconds = eta;
                        }
                        item.Status = ItemStatus.Done;
                        if (peer != null) lock (peerLock) peer.LastSeenUtc = DateTime.UtcNow;
                        ok++;
                        if (ack == "SKIPPED")
                        {
                            item.ErrorReason = L.T("Skipped (already exists)", "Đã bỏ qua (trùng tên)");
                            okList.Add(L.T("[Skipped] ", "[Bỏ qua] ") + item.DisplayName);
                            Log("bo qua (trung ten): " + item.DisplayName + " -> " + targetName);
                        }
                        else
                        {
                            okList.Add((item.IsDir ? L.T("[Folder] ", "[Thư mục] ") : "") + item.DisplayName);
                            Log("gui xong muc: " + item.DisplayName + " -> " + targetName + " (" + host + ":" + port + ") " + idx + "/" + job.Items.Count + " [ENC]" + (item.IsDir ? " DIR" : " sha256=" + ack));
                        }
                        MarkTransferUiDirty();
                    }
                    catch (Exception ex)
                    {
                        bool wasCancel = job.CancelRequested || item.CancelRequested || (ex is OperationCanceledException);
                        closeConn();
                        if (wasCancel)
                        {
                            item.Status = ItemStatus.Cancelled;
                            item.ErrorReason = L.T("Cancelled", "Đã hủy");
                            cancelled++;
                            if (!item.IsDir && !string.IsNullOrEmpty(item.SourcePath)) retryPaths.Add(item.SourcePath);
                            Log("huy muc gui: " + item.DisplayName);
                        }
                        else
                        {
                            fail++;
                            string reason;
                            if (ex is TimeoutException) reason = L.T("Timed out waiting for response from " + targetName, "Hết thời gian chờ phản hồi từ " + targetName);
                            else if (ex is SocketException) reason = L.T("Cannot connect to " + targetName + " (" + ((SocketException)ex).SocketErrorCode + ")", "Không kết nối được tới " + targetName + " (" + ((SocketException)ex).SocketErrorCode + ")");
                            else if (ex is CryptographicException) reason = L.T("Auth/encryption error: ", "Lỗi xác thực/mã hóa: ") + ex.Message;
                            else if (ex is IOException && ex.Message.Contains("not_paired")) reason = L.T("Device is not paired or pairing was revoked", "Máy đích chưa ghép đôi hoặc đã thu hồi");
                            else if (ex is IOException && ex.Message.Contains("encryption_required")) reason = L.T("Device requires encrypted pairing", "Máy đích yêu cầu ghép đôi mã hóa");
                            else if (ex is IOException && ex.Message.Contains("rejected_by_user")) reason = L.T("Receiver declined the large file", "Người nhận đã từ chối nhận file lớn");
                            else if (ex is IOException && ex.Message.Contains("invalid_path")) reason = L.T("Receiver rejected invalid path", "Máy đích từ chối đường dẫn không hợp lệ");
                            else if (ex is IOException && ex.Message.Contains("SHA256")) reason = L.T("SHA256 integrity check failed", "Kiểm tra toàn vẹn SHA256 không khớp");
                            else if (ex is UnauthorizedAccessException) reason = L.T("Permission denied reading file", "Không có quyền đọc file");
                            else reason = ex.Message;
                            item.Status = ItemStatus.Failed;
                            item.ErrorReason = reason;
                            if (firstReason.Length == 0) firstReason = reason;
                            failList.Add("✗ " + item.DisplayName + " — " + reason);
                            if (!string.IsNullOrEmpty(item.SourcePath)) retryPaths.Add(item.SourcePath);
                            Log("gui loi muc: " + item.DisplayName + " : " + reason);
                        }
                        MarkTransferUiDirty();
                    }
                }

                if (connReady)
                {
                    try
                    {
                        if (encCh != null) encCh.WriteFrameString(EncryptedChannel.FRAME_BYE, "bye");
                        if (ns != null) ns.Flush();
                    }
                    catch { }
                }
            }
            finally
            {
                closeConn();
                job.SpeedBytesPerSec = 0;
                job.EtaSeconds = -1;
                job.FinishedAt = DateTime.Now;
                if (job.CancelRequested && ok == 0 && fail == 0) job.Status = ItemStatus.Cancelled;
                else if (fail > 0) job.Status = ItemStatus.Failed;
                else if (cancelled > 0) job.Status = ItemStatus.Cancelled;
                else job.Status = ItemStatus.Done;
                sending = false;
                MarkTransferUiDirty();
            }

            bool allOk = (fail == 0 && cancelled == 0);
            FlashOverlayResult(allOk);
            PlayNotifSound(!allOk);

            var topNames = new List<string>();
            if (job.OriginalPaths != null && job.OriginalPaths.Length > 0)
            {
                for (int i = 0; i < job.OriginalPaths.Length; i++)
                    topNames.Add(Path.GetFileName(job.OriginalPaths[i].TrimEnd('\\', '/')));
            }
            else if (job.Items.Count > 0) topNames.Add(job.Items[0].DisplayName);

            string retryJoined = string.Join("|", retryPaths.ToArray());
            if (allOk)
            {
                string encTag = job.Encrypted ? " · 🔒" : "";
                string title;
                string detail;
                if (fileCount == 0 && emptyDirCount > 0 && topNames.Count == 1)
                {
                    title = L.T("Sent folder: " + topNames[0], "Đã gửi thư mục: " + topNames[0]);
                    detail = L.T("To " + targetName + " · " + emptyDirCount + " empty folder(s)", "Sang " + targetName + " · " + emptyDirCount + " thư mục rỗng") + encTag;
                }
                else if (fileCount == 1 && emptyDirCount == 0 && topNames.Count == 1 && !Directory.Exists(job.OriginalPaths.Length > 0 ? job.OriginalPaths[0] : ""))
                {
                    title = L.T("Sent: " + topNames[0], "Đã gửi: " + topNames[0]);
                    detail = L.T("To " + targetName, "Sang " + targetName) + " · " + FormatBytes(job.TotalBytes) + encTag;
                }
                else
                {
                    title = L.T("Sent: " + FormatSummary(topNames), "Đã gửi: " + FormatSummary(topNames));
                    detail = L.T("To " + targetName + " · " + fileCount + " file(s)" + (emptyDirCount > 0 ? ", " + emptyDirCount + " empty folder(s)" : ""),
                                 "Sang " + targetName + " · " + fileCount + " file" + (emptyDirCount > 0 ? ", " + emptyDirCount + " thư mục rỗng" : "")) + " · " + FormatBytes(job.TotalBytes) + encTag;
                }
                string extra = okList.Count > 1 ? string.Join("\n", okList.ToArray()) : "";
                AddNotification("send", title, detail, "", targetName, extra);
            }
            else
            {
                string title = (cancelled > 0 && fail == 0)
                    ? L.T("Cancelled send: " + FormatSummary(topNames), "Đã hủy gửi: " + FormatSummary(topNames))
                    : L.T("Could not send: " + FormatSummary(topNames), "Không gửi được: " + FormatSummary(topNames));
                string detail = (ok > 0 ? L.T("Sent " + ok + "/" + job.Items.Count + " · ", "Đã gửi " + ok + "/" + job.Items.Count + " · ") : "") +
                    (cancelled > 0 && fail == 0 ? L.T("Cancelled " + cancelled + " item(s)", "Đã hủy " + cancelled + " mục") : firstReason);
                var allLines = new List<string>(failList);
                foreach (var o in okList) allLines.Add("✓ " + o);
                AddNotification("error", title, detail, "", targetName, allLines.Count > 1 ? string.Join("\n", allLines.ToArray()) : "", job.PeerId, retryJoined);
            }
        }

        void CancelJob(TransferJob job)
        {
            if (job == null) return;
            job.CancelRequested = true;
            lock (jobsLock)
            {
                for (int i = 0; i < job.Items.Count; i++)
                {
                    var it = job.Items[i];
                    if (it.Status == ItemStatus.Queued) { it.CancelRequested = true; it.Status = ItemStatus.Cancelled; it.ErrorReason = L.T("Cancelled", "Đã hủy"); }
                    else if (it.Status == ItemStatus.Active) { it.CancelRequested = true; }
                }
                if (job.Status == ItemStatus.Queued) { job.Status = ItemStatus.Cancelled; job.FinishedAt = DateTime.Now; }
            }
            var cli = job.ActiveClient;
            if (cli != null) { try { cli.Close(); } catch { } }
            MarkTransferUiDirty();
            Log("yeu cau huy job=" + job.JobId + " dir=" + job.Direction);
        }

        void CancelItem(TransferJob job, TransferItemState item)
        {
            if (job == null || item == null) return;
            item.CancelRequested = true;
            if (item.Status == ItemStatus.Queued)
            {
                item.Status = ItemStatus.Cancelled;
                item.ErrorReason = L.T("Cancelled", "Đã hủy");
                MarkTransferUiDirty();
                return;
            }
            if (item.Status == ItemStatus.Active)
            {
                var cli = job.ActiveClient;
                if (cli != null) { try { cli.Close(); } catch { } }
                MarkTransferUiDirty();
            }
            Log("yeu cau huy item=" + item.DisplayName + " job=" + job.JobId);
        }

        void CancelAllTransfers()
        {
            List<TransferJob> snap;
            lock (jobsLock) snap = new List<TransferJob>(activeJobs);
            for (int i = 0; i < snap.Count; i++)
            {
                if (snap[i].Status == ItemStatus.Active || snap[i].Status == ItemStatus.Queued)
                    CancelJob(snap[i]);
            }
        }

        void RetrySingleItem(TransferJob job, TransferItemState item)
        {
            if (job == null || item == null || job.Direction != "send") return;
            PeerInfo peer = null;
            lock (peerLock) peersById.TryGetValue(job.PeerId, out peer);
            if (peer == null)
            {
                MessageBox.Show(L.T("Device '" + job.PeerName + "' was not found in paired devices.", "Không tìm thấy máy đích '" + job.PeerName + "' trong danh sách đã ghép đôi."), L.T("Cannot retry", "Không thể gửi lại"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (item.Entry != null && (item.Entry.IsDir ? Directory.Exists(item.Entry.FullPath) : File.Exists(item.Entry.FullPath)))
            {
                var single = new List<TransferEntry> { item.Entry };
                EnqueueSendJob(peer, new string[] { item.Entry.FullPath }, single);
            }
            else if (!string.IsNullOrEmpty(item.SourcePath) && (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath)))
            {
                EnqueueSendJob(peer, new string[] { item.SourcePath }, null);
            }
            else
            {
                MessageBox.Show(L.T("Source file no longer exists:\n", "File gốc không còn tồn tại:\n") + item.SourcePath, L.T("Cannot retry", "Không thể gửi lại"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void RetryFailedItemsInJob(TransferJob job)
        {
            if (job == null || job.Direction != "send") return;
            PeerInfo peer = null;
            lock (peerLock) peersById.TryGetValue(job.PeerId, out peer);
            if (peer == null)
            {
                MessageBox.Show(L.T("Device '" + job.PeerName + "' was not found in paired devices.", "Không tìm thấy máy đích '" + job.PeerName + "' trong danh sách đã ghép đôi."), L.T("Cannot retry", "Không thể gửi lại"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var entries = new List<TransferEntry>();
            var paths = new List<string>();
            for (int i = 0; i < job.Items.Count; i++)
            {
                var it = job.Items[i];
                if ((it.Status == ItemStatus.Failed || it.Status == ItemStatus.Cancelled) && it.Entry != null)
                {
                    if (it.Entry.IsDir ? Directory.Exists(it.Entry.FullPath) : File.Exists(it.Entry.FullPath))
                    {
                        entries.Add(it.Entry);
                        paths.Add(it.Entry.FullPath);
                    }
                }
            }
            if (entries.Count == 0 && job.OriginalPaths != null && job.OriginalPaths.Length > 0)
            {
                EnqueueSendJob(peer, job.OriginalPaths, null);
                return;
            }
            if (entries.Count > 0) EnqueueSendJob(peer, paths.ToArray(), entries);
        }

        void RetryFromNotification(Notif item)
        {
            if (item == null || string.IsNullOrEmpty(item.RetryPaths)) return;
            PeerInfo peer = null;
            lock (peerLock)
            {
                if (!string.IsNullOrEmpty(item.RetryPeerId)) peersById.TryGetValue(item.RetryPeerId, out peer);
                if (peer == null && !string.IsNullOrEmpty(item.Peer))
                {
                    foreach (var p in peersById.Values)
                        if (DisplayNameOf(p).Equals(item.Peer, StringComparison.OrdinalIgnoreCase) || p.RawName.Equals(item.Peer, StringComparison.OrdinalIgnoreCase))
                        { peer = p; break; }
                }
            }
            if (peer == null)
            {
                MessageBox.Show(L.T("Device '" + item.Peer + "' was not found.", "Không tìm thấy máy đích '" + item.Peer + "'."), L.T("Cannot retry", "Không thể gửi lại"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var raw = item.RetryPaths.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            var existing = new List<string>();
            for (int i = 0; i < raw.Length; i++)
                if (File.Exists(raw[i]) || Directory.Exists(raw[i])) existing.Add(raw[i]);
            if (existing.Count == 0)
            {
                MessageBox.Show(L.T("The source files no longer exist on this PC.", "Các file gốc không còn tồn tại trên máy."), L.T("Cannot retry", "Không thể gửi lại"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            EnqueueSendJob(peer, existing.ToArray(), null);
            if (notifPanel != null && notifPanel.Visible) notifPanel.Hide();
            ToggleTransferPanel();
        }

        void EnsureTransferTimer()
        {
            if (transferUiTimer != null) return;
            transferUiTimer = new System.Windows.Forms.Timer { Interval = 300 };
            transferUiTimer.Tick += (s, e) => {
                if (transferPanel == null || !transferPanel.Visible) { transferUiTimer.Stop(); return; }
                if (renderedTransferUiVersion != transferUiVersion) BuildTransferPanel();
                else RefreshTransferPanelValues();
            };
        }

        void ToggleTransferPanel()
        {
            try
            {
                if (transferPanel != null && transferPanel.Visible)
                {
                    transferPanel.Hide();
                    if (transferUiTimer != null) transferUiTimer.Stop();
                    return;
                }
                if (notifPanel != null && notifPanel.Visible) notifPanel.Hide();
                if (statusPill != null && statusPill.Visible) statusPill.Hide();
                BuildTransferPanel();
                transferPanel.TopMost = TopMost;
                transferPanel.Show();
                Win32.SetWindowPos(Handle, TopMost ? Win32.HWND_TOPMOST : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
                Win32.SetWindowPos(transferPanel.Handle, TopMost ? Win32.HWND_TOPMOST : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
                EnsureTransferTimer();
                transferUiTimer.Start();
            }
            catch (Exception ex) { Log("loi mo transferPanel: " + ex.Message); }
        }

        static string StatusTextOf(TransferItemState it)
        {
            if (it.Status == ItemStatus.Queued) return L.T("Queued...", "Đang chờ...");
            if (it.Status == ItemStatus.Active)
            {
                int pct = it.TotalBytes > 0 ? (int)Math.Round(it.BytesDone * 100.0 / it.TotalBytes) : 0;
                return FormatBytes(it.BytesDone) + " / " + FormatBytes(it.TotalBytes) + " (" + Math.Min(100, Math.Max(0, pct)) + "%)";
            }
            if (it.Status == ItemStatus.Done) return it.IsDir ? L.T("Folder created", "Đã tạo thư mục") : (L.T("Completed · ", "Hoàn tất · ") + FormatBytes(it.TotalBytes));
            if (it.Status == ItemStatus.Cancelled) return L.T("Cancelled", "Đã hủy");
            return string.IsNullOrEmpty(it.ErrorReason) ? L.T("Error", "Lỗi") : (L.T("Error: ", "Lỗi: ") + it.ErrorReason);
        }

        static string JobSummaryText(TransferJob j)
        {
            int done = 0;
            for (int i = 0; i < j.Items.Count; i++) if (j.Items[i].Status == ItemStatus.Done) done++;
            int pct = j.TotalBytes > 0 ? (int)Math.Round(j.BytesDone * 100.0 / j.TotalBytes) : (j.Status == ItemStatus.Done ? 100 : 0);
            if (j.Status == ItemStatus.Queued) return L.T("Queued · " + j.Items.Count + " item(s)", "Đang chờ · " + j.Items.Count + " mục");
            if (j.Status == ItemStatus.Active)
            {
                string sp = FormatSpeed(j.SpeedBytesPerSec);
                string eta = FormatEta(j.EtaSeconds);
                return pct + "% · " + done + "/" + j.Items.Count + (sp.Length > 0 ? (" · " + sp) : "") + (eta.Length > 0 ? (" · ETA " + eta) : "");
            }
            if (j.Status == ItemStatus.Done) return L.T("Completed · ", "Hoàn tất · ") + done + "/" + j.Items.Count + " · " + FormatBytes(j.TotalBytes);
            if (j.Status == ItemStatus.Cancelled) return L.T("Cancelled · ", "Đã hủy · ") + done + "/" + j.Items.Count;
            return L.T("Failed · ", "Có lỗi · ") + done + "/" + j.Items.Count;
        }

        void RefreshTransferPanelValues()
        {
            List<TransferJob> snap;
            lock (jobsLock) snap = new List<TransferJob>(activeJobs);
            if (transferHeaderStatsLbl != null && !transferHeaderStatsLbl.IsDisposed)
            {
                int act = 0; double totSp = 0;
                for (int i = 0; i < snap.Count; i++)
                {
                    if (snap[i].Status == ItemStatus.Active) { act++; totSp += snap[i].SpeedBytesPerSec; }
                    else if (snap[i].Status == ItemStatus.Queued) act++;
                }
                transferHeaderStatsLbl.Text = act > 0 ? ("(" + act + L.T(" job(s)", " lô") + (totSp > 1 ? " · " + FormatSpeed(totSp) : "") + ")") : "";
            }
            for (int i = 0; i < snap.Count; i++)
            {
                var j = snap[i];
                Label jl;
                if (jobProgLabels.TryGetValue(j.JobId, out jl) && !jl.IsDisposed) jl.Text = JobSummaryText(j);
                for (int k = 0; k < j.Items.Count; k++)
                {
                    var it = j.Items[k];
                    Label il;
                    if (itemStatusLabels.TryGetValue(it.ItemId, out il) && !il.IsDisposed) il.Text = StatusTextOf(it);
                    ProgressBar pb;
                    if (itemProgBars.TryGetValue(it.ItemId, out pb) && !pb.IsDisposed)
                    {
                        int v = it.TotalBytes > 0 ? (int)Math.Round(it.BytesDone * 100.0 / it.TotalBytes) : (it.Status == ItemStatus.Done ? 100 : 0);
                        pb.Value = Math.Max(0, Math.Min(100, v));
                    }
                }
            }
        }

        void BuildTransferPanel()
        {
            if (transferPanel == null)
            {
                transferPanel = new Form
                {
                    FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = TopMost,
                    StartPosition = FormStartPosition.Manual, BackColor = Color.FromArgb(30, 41, 59), Width = 492
                };
            }
            transferPanel.TopMost = TopMost;
            transferPanel.SuspendLayout();
            transferPanel.Controls.Clear();
            jobStatsLabels.Clear();
            jobProgLabels.Clear();
            itemStatusLabels.Clear();
            itemProgBars.Clear();
            renderedTransferUiVersion = transferUiVersion;

            int pw = transferPanel.Width;
            List<TransferJob> snap;
            lock (jobsLock) snap = new List<TransferJob>(activeJobs);
            bool anyActive = false;
            for (int i = 0; i < snap.Count; i++)
                if (snap[i].Status == ItemStatus.Active || snap[i].Status == ItemStatus.Queued) { anyActive = true; break; }

            var header = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Color.FromArgb(15, 23, 42) };
            var hLabel = new Label { Text = L.T("Transfers", "Truyền tải"), ForeColor = Color.White, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Location = new Point(12, 9), AutoSize = true };
            transferHeaderStatsLbl = new Label { Text = "", ForeColor = Color.FromArgb(125, 211, 252), Font = new Font("Segoe UI", 8.8f), Location = new Point(92, 12), AutoSize = true };

            int rx = pw - 34;
            var closeBtn = new Button { Text = "×", Width = 28, Height = 26, Location = new Point(rx, 7), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), Cursor = Cursors.Hand };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.Click += (s, e) => { transferPanel.Hide(); if (transferUiTimer != null) transferUiTimer.Stop(); };
            rx -= 94;
            var notifBtn = new Button { Text = L.T("Notifications", "Thông báo"), Width = 90, Height = 26, Location = new Point(rx, 7), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
            notifBtn.FlatAppearance.BorderSize = 0;
            notifBtn.Click += (s, e) => { transferPanel.Hide(); if (transferUiTimer != null) transferUiTimer.Stop(); ToggleNotifPanel(); };
            header.Controls.AddRange(new Control[] { hLabel, transferHeaderStatsLbl, notifBtn, closeBtn });

            if (anyActive)
            {
                rx -= 84;
                var cancelAllBtn = new Button { Text = L.T("Cancel All", "Hủy tất cả"), Width = 80, Height = 26, Location = new Point(rx, 7), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(185, 28, 28), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
                cancelAllBtn.FlatAppearance.BorderSize = 0;
                cancelAllBtn.Click += (s, e) => CancelAllTransfers();
                header.Controls.Add(cancelAllBtn);
            }
            transferPanel.Controls.Add(header);

            var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(30, 41, 59) };
            transferPanel.Controls.Add(list);
            list.BringToFront();

            int y = 4;
            if (snap.Count == 0)
            {
                list.Controls.Add(new Label { Text = L.T("No active file transfers right now.", "Hiện không có file nào đang gửi hoặc nhận."), ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 9.5f), Location = new Point(12, 14), AutoSize = true });
                y = 48;
            }
            else
            {
                var jobFont = new Font("Segoe UI", 9.2f, FontStyle.Bold);
                var subFont = new Font("Segoe UI", 8.1f);
                var btnFont = new Font("Segoe UI", 8.0f, FontStyle.Bold);
                int rowW = pw - 22;

                for (int i = 0; i < snap.Count; i++)
                {
                    var j = snap[i];
                    var jBox = new Panel { Location = new Point(6, y), Width = rowW - 4, BackColor = Color.FromArgb(15, 23, 42) };
                    string arrow = j.Direction == "send" ? L.T("↑ Sending to ", "↑ Gửi tới ") : L.T("↓ Receiving from ", "↓ Nhận từ ");
                    string lockTxt = j.Encrypted ? " 🔒" : "";
                    var jTitle = new Label { Text = arrow + j.PeerName + lockTxt, ForeColor = Color.White, Font = jobFont, Location = new Point(10, 6), Size = new Size(rowW - 140, 19), AutoEllipsis = true };
                    var jProg = new Label { Text = JobSummaryText(j), ForeColor = j.Status == ItemStatus.Failed ? Color.FromArgb(248, 113, 113) : (j.Status == ItemStatus.Done ? Color.FromArgb(52, 211, 153) : Color.FromArgb(125, 211, 252)), Font = subFont, Location = new Point(10, 25), Size = new Size(rowW - 140, 16), AutoEllipsis = true };
                    jobProgLabels[j.JobId] = jProg;
                    jBox.Controls.Add(jTitle);
                    jBox.Controls.Add(jProg);

                    int jrx = jBox.Width - 8;
                    if (j.Status == ItemStatus.Active || j.Status == ItemStatus.Queued)
                    {
                        var capJ = j;
                        var cb = new Button { Text = L.T("Cancel", "Hủy lô"), Width = 62, Height = 24, Location = new Point(jrx - 62, 9), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(185, 28, 28), Font = btnFont, Cursor = Cursors.Hand };
                        cb.FlatAppearance.BorderSize = 0;
                        cb.Click += (s, e) => CancelJob(capJ);
                        jBox.Controls.Add(cb);
                    }
                    else
                    {
                        var capJ = j;
                        var rm = new Button { Text = "×", Width = 24, Height = 24, Location = new Point(jrx - 24, 9), FlatStyle = FlatStyle.Flat, ForeColor = Color.FromArgb(148, 163, 184), BackColor = Color.FromArgb(30, 41, 59), Font = new Font("Segoe UI", 10f, FontStyle.Bold), Cursor = Cursors.Hand };
                        rm.FlatAppearance.BorderSize = 0;
                        rm.Click += (s, e) => { lock (jobsLock) activeJobs.Remove(capJ); MarkTransferUiDirty(); BuildTransferPanel(); };
                        jBox.Controls.Add(rm);
                        jrx -= 28;
                        bool hasRetry = false;
                        if (j.Direction == "send")
                            for (int k = 0; k < j.Items.Count; k++)
                                if (j.Items[k].Status == ItemStatus.Failed || j.Items[k].Status == ItemStatus.Cancelled) { hasRetry = true; break; }
                        if (hasRetry)
                        {
                            var rb = new Button { Text = L.T("Retry Failed", "Gửi lại lỗi"), Width = 80, Height = 24, Location = new Point(jrx - 80, 9), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(37, 99, 235), Font = btnFont, Cursor = Cursors.Hand };
                            rb.FlatAppearance.BorderSize = 0;
                            rb.Click += (s, e) => RetryFailedItemsInJob(capJ);
                            jBox.Controls.Add(rb);
                        }
                    }

                    int iy = 44;
                    int maxItems = Math.Min(j.Items.Count, 30);
                    for (int k = 0; k < maxItems; k++)
                    {
                        var it = j.Items[k];
                        var capJ = j;
                        var capIt = it;
                        var iName = new Label { Text = it.DisplayName, ForeColor = Color.FromArgb(226, 232, 240), Font = new Font("Segoe UI", 8.5f), Location = new Point(12, iy), Size = new Size(jBox.Width - 94, 17), AutoEllipsis = true };
                        var iStat = new Label { Text = StatusTextOf(it), ForeColor = it.Status == ItemStatus.Failed ? Color.FromArgb(248, 113, 113) : (it.Status == ItemStatus.Done ? Color.FromArgb(52, 211, 153) : Color.FromArgb(148, 163, 184)), Font = new Font("Segoe UI", 7.8f), Location = new Point(12, iy + 16), Size = new Size(jBox.Width - 94, 15), AutoEllipsis = true };
                        itemStatusLabels[it.ItemId] = iStat;
                        jBox.Controls.Add(iName);
                        jBox.Controls.Add(iStat);

                        int barY = iy + 32;
                        if (it.Status == ItemStatus.Active || it.Status == ItemStatus.Queued)
                        {
                            int pv = it.TotalBytes > 0 ? (int)Math.Round(it.BytesDone * 100.0 / it.TotalBytes) : 0;
                            var pb = new ProgressBar { Location = new Point(12, barY), Size = new Size(jBox.Width - 94, 6), Minimum = 0, Maximum = 100, Value = Math.Max(0, Math.Min(100, pv)) };
                            itemProgBars[it.ItemId] = pb;
                            jBox.Controls.Add(pb);

                            var cb = new Button { Text = L.T("Cancel", "Hủy"), Width = 62, Height = 22, Location = new Point(jBox.Width - 72, iy + 6), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(153, 27, 27), Font = btnFont, Cursor = Cursors.Hand };
                            cb.FlatAppearance.BorderSize = 0;
                            cb.Click += (s, e) => CancelItem(capJ, capIt);
                            jBox.Controls.Add(cb);
                            iy += 44;
                        }
                        else if (j.Direction == "send" && (it.Status == ItemStatus.Failed || it.Status == ItemStatus.Cancelled))
                        {
                            var rb = new Button { Text = L.T("Retry", "Thử lại"), Width = 62, Height = 22, Location = new Point(jBox.Width - 72, iy + 4), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(37, 99, 235), Font = btnFont, Cursor = Cursors.Hand };
                            rb.FlatAppearance.BorderSize = 0;
                            rb.Click += (s, e) => RetrySingleItem(capJ, capIt);
                            jBox.Controls.Add(rb);
                            iy += 36;
                        }
                        else if (j.Direction == "receive" && it.Status == ItemStatus.Done && !string.IsNullOrEmpty(it.DestPath))
                        {
                            var ob = new Button { Text = L.T("Open", "Mở"), Width = 62, Height = 22, Location = new Point(jBox.Width - 72, iy + 4), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(51, 65, 85), Font = btnFont, Cursor = Cursors.Hand };
                            ob.FlatAppearance.BorderSize = 0;
                            ob.Click += (s, e) => OpenReceived(capIt.DestPath);
                            jBox.Controls.Add(ob);
                            iy += 36;
                        }
                        else iy += 34;
                    }
                    if (j.Items.Count > maxItems)
                    {
                        jBox.Controls.Add(new Label { Text = L.T("... and " + (j.Items.Count - maxItems) + " more item(s)", "... và " + (j.Items.Count - maxItems) + " mục khác"), ForeColor = Color.FromArgb(148, 163, 184), Font = subFont, Location = new Point(12, iy), AutoSize = true });
                        iy += 20;
                    }
                    jBox.Height = iy + 6;
                    list.Controls.Add(jBox);
                    y += jBox.Height + 6;
                }
            }

            int panelH = 40 + Math.Min(Math.Max(y, 50), 420);
            var wa = Screen.FromPoint(centerPt).WorkingArea;
            if (panelH > wa.Height - 16) panelH = wa.Height - 16;
            transferPanel.Height = panelH;
            int px = centerPt.X - transferPanel.Width / 2;
            int py = (centerPt.Y - baseSize / 2) - panelH - 8;
            if (py < wa.Top) py = (centerPt.Y + baseSize / 2) + 8;
            if (py + panelH > wa.Bottom) py = wa.Bottom - panelH;
            if (py < wa.Top) py = wa.Top;
            if (px < wa.Left) px = wa.Left;
            if (px + transferPanel.Width > wa.Right) px = wa.Right - transferPanel.Width;
            transferPanel.Location = new Point(px, py);
            transferPanel.ResumeLayout(true);
            RefreshTransferPanelValues();
        }

        // ---- Thong bao ----
        static string NotifFilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notifications.txt"); } }
        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n"); }
        static string Unesc(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { char n = s[++i]; sb.Append(n == 't' ? '\t' : n == 'r' ? '\r' : n == 'n' ? '\n' : n); }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        void LoadNotifs()
        {
            try
            {
                if (!File.Exists(NotifFilePath)) return;
                foreach (var line in File.ReadAllLines(NotifFilePath, Encoding.UTF8))
                {
                    if (line.StartsWith("unread=")) { int.TryParse(line.Substring(7), out unread); continue; }
                    var p = line.Split('\t'); if (p.Length < 6) continue;
                    DateTime t; if (!DateTime.TryParse(p[0], out t)) t = DateTime.Now;
                    notifs.Add(new Notif {
                        Time = t, Kind = Unesc(p[1]), Title = Unesc(p[2]), Detail = Unesc(p[3]),
                        Path = Unesc(p[4]), Peer = Unesc(p[5]),
                        Extra = p.Length >= 7 ? Unesc(p[6]) : "",
                        RetryPeerId = p.Length >= 8 ? Unesc(p[7]) : "",
                        RetryPaths = p.Length >= 9 ? Unesc(p[8]) : ""
                    });
                    if (notifs.Count >= 50) break;
                }
                if (unread < 0) unread = 0;
            }
            catch { }
        }

        void SaveNotifsLocked()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("unread=" + unread);
                foreach (var n in notifs)
                    sb.AppendLine(n.Time.ToString("o") + "\t" + Esc(n.Kind) + "\t" + Esc(n.Title) + "\t" + Esc(n.Detail) + "\t" + Esc(n.Path) + "\t" + Esc(n.Peer) + "\t" + Esc(n.Extra) + "\t" + Esc(n.RetryPeerId) + "\t" + Esc(n.RetryPaths));
                File.WriteAllText(NotifFilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        void AddNotification(string kind, string title, string detail, string path, string peer, string extra = "", string retryPeerId = "", string retryPaths = "")
        {
            int count;
            lock (notifLock)
            {
                notifs.Insert(0, new Notif { Kind = kind, Title = title, Detail = detail, Path = path, Peer = peer, Extra = extra ?? "", RetryPeerId = retryPeerId ?? "", RetryPaths = retryPaths ?? "", Time = DateTime.Now });
                while (notifs.Count > 50) notifs.RemoveAt(notifs.Count - 1);
                unread++; count = unread;
                SaveNotifsLocked();
            }
            Log("thong bao moi kind=" + kind + " title=" + title + " peer=" + peer + " unread=" + count);
            try { BeginInvoke((Action)(() => { RenderFrame(); if (notifPanel != null && notifPanel.Visible) BuildNotifPanel(); })); } catch { }
        }

        void ToggleNotifPanel()
        {
            try
            {
                if (notifPanel != null && notifPanel.Visible) { notifPanel.Hide(); Log("dong danh sach thong bao"); return; }
                if (transferPanel != null && transferPanel.Visible) { transferPanel.Hide(); if (transferUiTimer != null) transferUiTimer.Stop(); }
                if (statusPill != null && statusPill.Visible) statusPill.Hide();
                lock (notifLock) { unread = 0; SaveNotifsLocked(); }
                BuildNotifPanel();
                RenderFrame();
                notifPanel.TopMost = TopMost;
                notifPanel.Show();
                // Khi tat AlwaysOnTop: dua tam ca dao va bang len truoc nhung KHONG dat TopMost=true
                Win32.SetWindowPos(Handle, TopMost ? Win32.HWND_TOPMOST : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
                Win32.SetWindowPos(notifPanel.Handle, TopMost ? Win32.HWND_TOPMOST : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
                Log("mo danh sach thong bao items=" + notifs.Count + " topMost=" + notifPanel.TopMost +
                    " panelLoc=" + notifPanel.Location.X + "," + notifPanel.Location.Y +
                    " panelSize=" + notifPanel.Width + "x" + notifPanel.Height +
                    " circleLoc=" + Location.X + "," + Location.Y);
            }
            catch (Exception ex) { Log("loi mo danh sach thong bao: " + ex.Message); }
        }

        void BuildNotifPanel()
        {
            if (notifPanel == null)
            {
                notifPanel = new Form
                {
                    FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = TopMost,
                    StartPosition = FormStartPosition.Manual, BackColor = Color.FromArgb(30, 41, 59), Width = 448
                };
            }
            notifPanel.TopMost = TopMost;
            notifPanel.Controls.Clear();
            int pw = notifPanel.Width;

            var header = new Panel { Dock = DockStyle.Top, Height = 38, BackColor = Color.FromArgb(15, 23, 42) };
            var hLabel = new Label { Text = L.T("Notifications", "Thông báo"), ForeColor = Color.White, Font = new Font("Segoe UI", 11, FontStyle.Bold), Location = new Point(12, 8), AutoSize = true };
            var clearCloseBtn = new Button { Text = L.T("Clear && close", "Xóa && đóng"), Width = 96, Height = 26, Location = new Point(pw - 96 - 38, 6), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 8.8f, FontStyle.Bold), Cursor = Cursors.Hand };
            clearCloseBtn.FlatAppearance.BorderSize = 0;
            clearCloseBtn.Click += (s, e) => { lock (notifLock) { notifs.Clear(); unread = 0; expandedNotif = null; SaveNotifsLocked(); } Log("xoa het & dong danh sach thong bao"); notifPanel.Hide(); RenderFrame(); };
            var closeBtn = new Button { Text = "×", Width = 30, Height = 26, Location = new Point(pw - 34, 6), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 12, FontStyle.Bold), Cursor = Cursors.Hand };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.Click += (s, e) => { notifPanel.Hide(); Log("dong danh sach thong bao (nut x)"); };
            header.Controls.AddRange(new Control[] { hLabel, clearCloseBtn, closeBtn });
            int totalJobsCount;
            lock (jobsLock) totalJobsCount = activeJobs.Count;
            if (totalJobsCount > 0)
            {
                int actCount = ActiveJobCount();
                string jTxt = actCount > 0 ? L.T("Transfers (" + actCount + ")", "Đang truyền (" + actCount + ")") : L.T("Transfers (" + totalJobsCount + ")", "Truyền tải (" + totalJobsCount + ")");
                var jobsBtn = new Button { Text = jTxt, Width = 112, Height = 26, Location = new Point(pw - 96 - 38 - 118, 6), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = actCount > 0 ? Color.FromArgb(37, 99, 235) : Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand };
                jobsBtn.FlatAppearance.BorderSize = 0;
                jobsBtn.Click += (s, e) => { notifPanel.Hide(); ToggleTransferPanel(); };
                header.Controls.Add(jobsBtn);
            }
            notifPanel.Controls.Add(header);

            var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(30, 41, 59) };
            notifPanel.Controls.Add(list); list.BringToFront();

            List<Notif> snapshot; lock (notifLock) snapshot = new List<Notif>(notifs);
            int y = 0;
            if (snapshot.Count == 0)
            {
                list.Controls.Add(new Label { Text = L.T("No notifications", "Chưa có thông báo"), ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 10), Location = new Point(12, 14), AutoSize = true });
                y = 48;
            }
            var headFont = new Font("Segoe UI", 9.8f, FontStyle.Bold);
            var subFont = new Font("Segoe UI", 8.9f);
            int textW = pw - 74;
            foreach (var n in snapshot)
            {
                var item = n;
                bool hasExtra = !string.IsNullOrEmpty(item.Extra);
                bool isExp = hasExtra && expandedNotif == item;
                string[] extraLines = isExp ? item.Extra.Split('\n') : new string[0];

                string head = item.Kind == "receive" ? L.T("Received from ", "Nhận file từ ") + item.Peer : item.Title;
                string sub = (item.Kind == "receive" ? item.Title + "  ·  " + item.Detail : item.Detail) + (hasExtra ? (isExp ? "  ·  ▲" : "  ·  ▼") : "") + "  ·  " + item.Time.ToString("HH:mm dd/MM");
                int headH = Math.Max(20, TextRenderer.MeasureText(head, headFont, new Size(textW, 80), TextFormatFlags.WordBreak).Height + 2);
                int subH = Math.Max(19, TextRenderer.MeasureText(sub, subFont, new Size(textW, 180), TextFormatFlags.WordBreak).Height + 4);
                int baseRowH = 8 + headH + 2 + subH + 8;
                int rowH = baseRowH + (isExp ? (extraLines.Length * 16 + 10) : 0);

                bool canRetry = item.Kind == "error" && !string.IsNullOrEmpty(item.RetryPaths);
                int rowTextW = canRetry ? (textW - 64) : textW;
                var row = new Panel { Location = new Point(0, y), Size = new Size(pw - 18, rowH), BackColor = Color.FromArgb(30, 41, 59), Cursor = Cursors.Hand };
                var l1 = new Label { Text = head, ForeColor = item.Kind == "error" ? Color.FromArgb(248, 113, 113) : Color.White, Font = headFont, Location = new Point(12, 7), Size = new Size(rowTextW, headH), AutoEllipsis = false, Cursor = Cursors.Hand };
                var l2 = new Label { Text = sub, ForeColor = Color.FromArgb(165, 180, 198), Font = subFont, Location = new Point(12, 9 + headH), Size = new Size(rowTextW, subH), AutoEllipsis = false, Cursor = Cursors.Hand };
                var del = new Button { Text = "×", Size = new Size(28, 28), Location = new Point(pw - 50, 10), FlatStyle = FlatStyle.Flat, ForeColor = Color.FromArgb(148, 163, 184), BackColor = Color.FromArgb(30, 41, 59), Font = new Font("Segoe UI", 12, FontStyle.Bold) };
                del.FlatAppearance.BorderSize = 0;
                EventHandler openRow = (s, e) => {
                    if (item.Kind == "receive") { Log("bam dong nhan file, mo Explorer chon file: " + item.Path); OpenReceived(item.Path); }
                    else if (hasExtra) { expandedNotif = (expandedNotif == item) ? null : item; BuildNotifPanel(); }
                    else Log("bam dong " + item.Kind + " (khong mo thu muc): " + item.Title);
                };
                row.Click += openRow; l1.Click += openRow; l2.Click += openRow;
                del.Click += (s, e) => { lock (notifLock) { if (expandedNotif == item) expandedNotif = null; notifs.Remove(item); SaveNotifsLocked(); } Log("xoa 1 thong bao kind=" + item.Kind + " title=" + item.Title); BuildNotifPanel(); };
                row.Controls.AddRange(new Control[] { l1, l2, del });
                if (canRetry)
                {
                    var retryBtn = new Button { Text = L.T("Retry", "Gửi lại"), Size = new Size(60, 24), Location = new Point(pw - 114, 12), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(37, 99, 235), Font = new Font("Segoe UI", 8.0f, FontStyle.Bold), Cursor = Cursors.Hand };
                    retryBtn.FlatAppearance.BorderSize = 0;
                    retryBtn.Click += (s, e) => RetryFromNotification(item);
                    row.Controls.Add(retryBtn);
                }
                if (isExp)
                {
                    var exLbl = new Label { Text = item.Extra, ForeColor = Color.FromArgb(203, 213, 225), Font = new Font("Segoe UI", 8.4f), Location = new Point(18, baseRowH - 2), Size = new Size(pw - 74, extraLines.Length * 16 + 4), BackColor = Color.FromArgb(15, 23, 42) };
                    exLbl.Click += openRow; row.Controls.Add(exLbl);
                }
                list.Controls.Add(row);
                y += rowH;
            }

            int panelH = 38 + Math.Min(Math.Max(y, 48), 54 * 7);
            var wa = Screen.FromPoint(centerPt).WorkingArea;
            if (panelH > wa.Height - 16) panelH = wa.Height - 16;
            notifPanel.Height = panelH;
            int px = centerPt.X - notifPanel.Width / 2;
            int py = (centerPt.Y - baseSize / 2) - panelH - 8;
            string side = "above";
            if (py < wa.Top) { py = (centerPt.Y + baseSize / 2) + 8; side = "below"; }
            if (py + panelH > wa.Bottom) py = wa.Bottom - panelH;
            if (py < wa.Top) py = wa.Top;
            if (px < wa.Left) px = wa.Left;
            if (px + notifPanel.Width > wa.Right) px = wa.Right - notifPanel.Width;
            notifPanel.Location = new Point(px, py);
            Log("vi tri danh sach side=" + side + " panelLoc=" + px + "," + py + " circleLoc=" + Location.X + "," + Location.Y + " workingArea=" + wa.Left + "," + wa.Top + "," + wa.Width + "x" + wa.Height);
        }

        // ---- Nhan file / thu muc (co chong path traversal) ----
        static void OpenFolder(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Log("loi mo thu muc " + dir + ": " + ex.Message); }
        }

        void ReceiveLoop()
        {
            var listener = new TcpListener(IPAddress.Any, cfg.Port);
            listener.Start();
            while (true)
            {
                var client = listener.AcceptTcpClient();
                new Thread(() => HandleReceive(client)) { IsBackground = true }.Start();
            }
        }

        string MapBatchRoot(string baseReceiveDir, string batchId, string rawRoot)
        {
            if (string.IsNullOrEmpty(batchId) || string.IsNullOrEmpty(rawRoot)) return rawRoot;
            lock (batchRootMap)
            {
                string baseFull = Path.GetFullPath(baseReceiveDir);
                string key = baseFull + "|" + batchId + "|" + rawRoot;
                string mapped;
                if (batchRootMap.TryGetValue(key, out mapped)) return mapped;
                Directory.CreateDirectory(baseFull);
                string cand = rawRoot;
                for (int i = 1; Directory.Exists(Path.Combine(baseFull, cand)) || File.Exists(Path.Combine(baseFull, cand)); i++)
                    cand = rawRoot + " (" + i + ")";
                batchRootMap[key] = cand;
                return cand;
            }
        }

        TransferJob GetOrCreateReceiveJob(string batchId, string peerId, string peerName, bool encrypted, TcpClient client)
        {
            lock (jobsLock)
            {
                if (!string.IsNullOrEmpty(batchId))
                {
                    TransferJob existing;
                    if (receiveJobsByBatch.TryGetValue(batchId, out existing))
                    {
                        existing.ActiveClient = client;
                        existing.Encrypted = encrypted;
                        if (existing.Status != ItemStatus.Cancelled) existing.Status = ItemStatus.Active;
                        return existing;
                    }
                }
                var job = new TransferJob
                {
                    Direction = "receive",
                    BatchId = batchId,
                    PeerId = peerId,
                    PeerName = peerName,
                    Encrypted = encrypted,
                    Status = ItemStatus.Active,
                    ActiveClient = client
                };
                activeJobs.Insert(0, job);
                PruneFinishedJobsLocked();
                if (!string.IsNullOrEmpty(batchId)) receiveJobsByBatch[batchId] = job;
                MarkTransferUiDirty();
                return job;
            }
        }

        bool ConfirmLargeIncomingFile(string senderName, string fileName, long size)
        {
            var done = new ManualResetEvent(false);
            bool accepted = false;
            try
            {
                BeginInvoke((Action)(() => {
                    try
                    {
                        using (var dlg = new Form
                        {
                            Text = L.T("Confirm Large File", "Xác nhận nhận file lớn"),
                            Size = new Size(420, 198),
                            FormBorderStyle = FormBorderStyle.FixedDialog,
                            StartPosition = FormStartPosition.CenterScreen,
                            MaximizeBox = false, MinimizeBox = false,
                            TopMost = true,
                            BackColor = Color.FromArgb(15, 23, 42),
                            ForeColor = Color.White
                        })
                        {
                            var lbl = new Label {
                                Text = L.T("Device '" + senderName + "' is sending a large file:\n" + fileName + "\nSize: " + FormatBytes(size) + "\n\nDo you want to accept this file?",
                                           "Máy '" + senderName + "' đang gửi file lớn:\n" + fileName + "\nDung lượng: " + FormatBytes(size) + "\n\nBạn có muốn nhận file này không?"),
                                Location = new Point(16, 14), Size = new Size(376, 86),
                                ForeColor = Color.FromArgb(226, 232, 240), Font = new Font("Segoe UI", 9.5f)
                            };
                            int leftSec = 60;
                            var yesBtn = new Button { Text = L.T("Accept", "Nhận file"), Location = new Point(176, 114), Width = 104, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(16, 185, 129), ForeColor = Color.White, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold) };
                            var noBtn = new Button { Text = L.T("Decline (60s)", "Từ chối (60s)"), Location = new Point(288, 114), Width = 104, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(185, 28, 28), ForeColor = Color.White, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
                            yesBtn.FlatAppearance.BorderSize = 0; noBtn.FlatAppearance.BorderSize = 0;
                            var tmr = new System.Windows.Forms.Timer { Interval = 1000 };
                            tmr.Tick += (s, e) => { leftSec--; noBtn.Text = L.T("Decline (" + leftSec + "s)", "Từ chối (" + leftSec + "s)"); if (leftSec <= 0) { tmr.Stop(); dlg.DialogResult = DialogResult.Cancel; dlg.Close(); } };
                            yesBtn.Click += (s, e) => { tmr.Stop(); dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                            noBtn.Click += (s, e) => { tmr.Stop(); dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                            dlg.FormClosed += (s, e) => tmr.Stop();
                            dlg.Controls.AddRange(new Control[] { lbl, yesBtn, noBtn });
                            dlg.AcceptButton = yesBtn; dlg.CancelButton = noBtn;
                            tmr.Start();
                            accepted = (dlg.ShowDialog() == DialogResult.OK);
                        }
                    }
                    catch { accepted = false; }
                    finally { done.Set(); }
                }));
                done.WaitOne(65000);
            }
            catch { accepted = false; }
            return accepted;
        }

        void HandleReceive(TcpClient client)
        {
            bool counted = false;
            TransferJob curJob = null;
            try
            {
                using (client)
                {
                    Net.TuneSocket(client, 15000);
                    string remoteIp = "";
                    try { var rep = client.Client.RemoteEndPoint as IPEndPoint; if (rep != null) remoteIp = rep.Address.ToString(); } catch { }
                    using (var ns = client.GetStream())
                    {
                        string firstLine = Net.ReadLineUtf8(ns);
                        if (string.IsNullOrEmpty(firstLine)) return;

                        if (Net.JsonGetLong(firstLine, "proto") != 2 || Net.JsonGetLong(firstLine, "enc") != 1)
                        {
                            byte[] er = Encoding.UTF8.GetBytes("ERR encryption_required\n");
                            ns.Write(er, 0, er.Length); ns.Flush();
                            string f1 = Net.JsonGet(firstLine, "from");
                            string sl = string.IsNullOrEmpty(f1) ? remoteIp : f1;
                            Log("nhan TU CHOI ket noi khong ma hoa tu " + sl);
                            AddNotification("error", L.T("Rejected transfer from " + sl, "Từ chối nhận từ " + sl), L.T("Requires DropIsland v4.0 encrypted connection", "Yêu cầu kết nối mã hóa DropIsland v4.0"), "", sl);
                            PlayNotifSound(true);
                            return;
                        }

                        string from = Net.JsonGet(firstLine, "from");
                        string fromId = Net.JsonGet(firstLine, "fromId");
                        string senderLabel = string.IsNullOrEmpty(from) ? remoteIp : from;
                        if (!IsSenderTrusted(fromId, from, remoteIp))
                        {
                            byte[] er = Encoding.UTF8.GetBytes("ERR not_paired\n");
                            ns.Write(er, 0, er.Length); ns.Flush();
                            Log("nhan TU CHOI chua ghep doi: from=" + senderLabel + " id=" + fromId);
                            AddNotification("error", L.T("Rejected transfer from " + senderLabel, "Từ chối nhận từ " + senderLabel), L.T("Device is not paired or pairing was revoked", "Máy chưa ghép đôi hoặc đã bị thu hồi ghép đôi"), "", senderLabel);
                            PlayNotifSound(true);
                            return;
                        }

                        byte[] peerKey = GetPeerKey(fromId);
                        if (peerKey == null)
                        {
                            byte[] er = Encoding.UTF8.GetBytes("ERR no_key\n");
                            ns.Write(er, 0, er.Length); ns.Flush();
                            return;
                        }

                        Interlocked.Increment(ref activeReceives); counted = true;
                        string cNonceB64 = Net.JsonGet(firstLine, "nonce");
                        byte[] cNonce = Convert.FromBase64String(cNonceB64);
                        byte[] sNonce = PairCrypto.RandomBytes(16);
                        string sNonceB64 = Convert.ToBase64String(sNonce);
                        byte[] encKey = PairCrypto.DeriveSessionKey(peerKey, "ENC:", cNonce, sNonce);
                        byte[] macKey = PairCrypto.DeriveSessionKey(peerKey, "MAC:", cNonce, sNonce);
                        byte[] sAuth = PairCrypto.ComputeHmacBytes(macKey, "SRV_AUTH:" + fromId + ":" + cNonceB64 + ":" + sNonceB64);
                        string srvResp = "{\"ok\":1,\"nonce\":\"" + sNonceB64 + "\",\"auth\":\"" + Convert.ToBase64String(sAuth) + "\"}\n";
                        byte[] rb = Encoding.UTF8.GetBytes(srvResp); ns.Write(rb, 0, rb.Length); ns.Flush();

                        string cliLine = Net.ReadLineUtf8(ns);
                        string cAuthB64 = Net.JsonGet(cliLine, "auth");
                        byte[] expC = PairCrypto.ComputeHmacBytes(macKey, "CLI_AUTH:" + fromId + ":" + cNonceB64 + ":" + sNonceB64);
                        if (!PairCrypto.ConstantTimeEquals(expC, Convert.FromBase64String(cAuthB64)))
                        {
                            byte[] er = Encoding.UTF8.GetBytes("ERR auth_failed\n");
                            ns.Write(er, 0, er.Length); ns.Flush();
                            Log("nhan TU CHOI auth_failed: from=" + senderLabel + " id=" + fromId);
                            return;
                        }
                        byte[] okA = Encoding.UTF8.GetBytes("OK AUTH\n"); ns.Write(okA, 0, okA.Length); ns.Flush();

                        var ch = new EncryptedChannel(ns, encKey, macKey);
                        var meter = new SpeedMeter(); meter.Reset();
                        while (true)
                        {
                            byte ft; byte[] fp;
                            if (!ch.ReadFrame(out ft, out fp)) break;
                            if (ft == EncryptedChannel.FRAME_BYE) break;
                            if (ft != EncryptedChannel.FRAME_HEADER) continue;
                            string hdr = Encoding.UTF8.GetString(fp);
                            curJob = ProcessReceiveEntry(hdr, remoteIp, ch, ns, client, meter, curJob);
                        }
                        if (curJob != null)
                        {
                            curJob.ActiveClient = null;
                            curJob.SpeedBytesPerSec = 0; curJob.EtaSeconds = -1;
                            curJob.FinishedAt = DateTime.Now;
                            if (curJob.Status == ItemStatus.Active) curJob.Status = curJob.CancelRequested ? ItemStatus.Cancelled : ItemStatus.Done;
                            MarkTransferUiDirty();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("nhan loi: " + ex.Message);
                if (curJob != null)
                {
                    curJob.ActiveClient = null;
                    curJob.SpeedBytesPerSec = 0; curJob.EtaSeconds = -1;
                    curJob.FinishedAt = DateTime.Now;
                    if (curJob.CancelRequested) curJob.Status = ItemStatus.Cancelled;
                    else curJob.Status = ItemStatus.Failed;
                    MarkTransferUiDirty();
                }
                if (counted) { FlashOverlayResult(false); PlayNotifSound(true); }
            }
            finally { if (counted) Interlocked.Decrement(ref activeReceives); }
        }

        TransferJob ProcessReceiveEntry(string header, string remoteIp, EncryptedChannel ch, NetworkStream ns,
            TcpClient client, SpeedMeter meter, TransferJob job)
        {
            string kind = Net.JsonGet(header, "kind");
            string name = Path.GetFileName(Net.JsonGet(header, "name"));
            string relPath = Net.JsonGet(header, "relPath");
            string batchId = Net.JsonGet(header, "batchId");
            string sampleHash = Net.JsonGet(header, "sampleHash");
            long size = Net.JsonGetLong(header, "size");
            string from = Net.JsonGet(header, "from");
            string fromId = Net.JsonGet(header, "fromId");
            int index = (int)Net.JsonGetLong(header, "index");
            int total = (int)Net.JsonGetLong(header, "total");
            if (index <= 0) index = 1; if (total <= 0) total = 1; if (index > total) total = index;

            if (!IsSenderTrusted(fromId, from, remoteIp))
            {
                ch.WriteFrameString(EncryptedChannel.FRAME_ACK, "ERR not_paired"); ns.Flush();
                string senderLabel = string.IsNullOrEmpty(from) ? remoteIp : from;
                Log("nhan TU CHOI chua ghep doi: from=" + senderLabel + " id=" + fromId + " ip=" + remoteIp);
                AddNotification("error", L.T("Rejected transfer from " + senderLabel, "Từ chối nhận từ " + senderLabel), L.T("Device is not paired or pairing was revoked", "Máy chưa ghép đôi hoặc đã bị thu hồi ghép đôi"), "", senderLabel);
                PlayNotifSound(true);
                return job;
            }

            if (!string.IsNullOrEmpty(from) || !string.IsNullOrEmpty(fromId))
            {
                lock (peerLock)
                {
                    foreach (var p in peersById.Values)
                        if ((!string.IsNullOrEmpty(fromId) && p.Id == fromId) ||
                            (!string.IsNullOrEmpty(from) && p.RawName.Equals(from, StringComparison.OrdinalIgnoreCase)))
                            p.LastSeenUtc = DateTime.UtcNow;
                }
            }

            string senderDisplay = string.IsNullOrEmpty(from) ? remoteIp : from;
            string recvBaseDir = Net.GetReceiveBaseDir(cfg.ReceiveDir, cfg.SubfolderBySender, senderDisplay);
            Directory.CreateDirectory(recvBaseDir);

            string mappedRoot = "";
            if (!string.IsNullOrEmpty(relPath))
            {
                string[] segs = relPath.Replace('\\', '/').TrimStart('/').Split('/');
                if (segs.Length > 0)
                {
                    // Khi dung Resume hoac overwrite/skip thi giu nguyen ten thu muc goc; rename moi them (1)
                    if (cfg.DuplicatePolicy == "rename") mappedRoot = MapBatchRoot(recvBaseDir, batchId, segs[0]);
                    else mappedRoot = segs[0];
                }
            }

            if (job == null) job = GetOrCreateReceiveJob(batchId, fromId, senderDisplay, true, client);
            else { job.ActiveClient = client; job.Encrypted = true; }

            var itemState = new TransferItemState
            {
                DisplayName = string.IsNullOrEmpty(relPath) ? name : relPath,
                TotalBytes = kind == "dir" ? 0 : size,
                IsDir = kind == "dir",
                Status = ItemStatus.Active
            };
            lock (jobsLock)
            {
                job.Items.Add(itemState);
                if (kind != "dir") job.TotalBytes += size;
            }
            MarkTransferUiDirty();

            if (kind == "dir")
            {
                string destDir = Net.SafeResolveDest(recvBaseDir, relPath, mappedRoot);
                if (destDir == null)
                {
                    ch.WriteFrameString(EncryptedChannel.FRAME_ACK, "ERR invalid_path"); ns.Flush();
                    itemState.Status = ItemStatus.Failed; itemState.ErrorReason = L.T("Invalid path", "Đường dẫn không hợp lệ");
                    return job;
                }
                Directory.CreateDirectory(destDir);
                itemState.DestPath = destDir;
                itemState.Status = ItemStatus.Done;
                ch.WriteFrameString(EncryptedChannel.FRAME_ACK, "OK DIR"); ns.Flush();
                Log("nhan xong thu muc rong: " + destDir + " from=" + senderDisplay + " idx=" + index + "/" + total);
                if (index == total) { FlashOverlayResult(true); PlayNotifSound(false); }
                if (!string.IsNullOrEmpty(batchId))
                {
                    lock (batchRootMap)
                    {
                        int dc = 0; batchDirCount.TryGetValue(batchId, out dc); batchDirCount[batchId] = dc + 1;
                        if (index == total)
                        {
                            int fc = 0; batchFileCount.TryGetValue(batchId, out fc);
                            long bc = 0; batchByteCount.TryGetValue(batchId, out bc);
                            string rootDest = Path.Combine(recvBaseDir, mappedRoot);
                            AddNotification("receive", mappedRoot + " (" + fc + L.T(" file(s)", " file") + (batchDirCount[batchId] > 0 ? L.T(", " + batchDirCount[batchId] + " empty folder(s)", ", " + batchDirCount[batchId] + " thư mục rỗng") : "") + ")", FormatBytes(bc) + " · 🔒", rootDest, senderDisplay);
                        }
                    }
                }
                MarkTransferUiDirty();
                return job;
            }

            if (name.Length == 0 || size < 0) return job;
            string dest;
            if (!string.IsNullOrEmpty(relPath))
            {
                dest = Net.SafeResolveDest(recvBaseDir, relPath, mappedRoot);
                if (dest == null)
                {
                    ch.WriteFrameString(EncryptedChannel.FRAME_RESUME, "ERR invalid_path"); ns.Flush();
                    itemState.Status = ItemStatus.Failed; itemState.ErrorReason = L.T("Invalid path", "Đường dẫn không hợp lệ");
                    return job;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
            }
            else
            {
                dest = Path.Combine(recvBaseDir, name);
            }

            // Hoi xac nhan truoc khi nhan file lon
            if (cfg.ConfirmLargeFiles && size >= (long)cfg.LargeFileThresholdMB * 1024L * 1024L)
            {
                if (!ConfirmLargeIncomingFile(senderDisplay, itemState.DisplayName, size))
                {
                    ch.WriteFrameString(EncryptedChannel.FRAME_RESUME, "ERR rejected_by_user"); ns.Flush();
                    itemState.Status = ItemStatus.Cancelled;
                    itemState.ErrorReason = L.T("Declined large file", "Đã từ chối file lớn");
                    Log("tu choi file lon tu " + senderDisplay + ": " + itemState.DisplayName + " (" + FormatBytes(size) + ")");
                    MarkTransferUiDirty();
                    return job;
                }
            }

            // Xu ly trung ten file theo chinh sach DuplicatePolicy
            if (File.Exists(dest))
            {
                if (cfg.DuplicatePolicy == "skip")
                {
                    ch.WriteFrameString(EncryptedChannel.FRAME_RESUME, "SKIP"); ns.Flush();
                    itemState.DestPath = dest;
                    itemState.Status = ItemStatus.Done;
                    itemState.ErrorReason = L.T("Skipped (already exists)", "Đã bỏ qua (trùng tên)");
                    Log("bo qua file trung ten: " + dest);
                    MarkTransferUiDirty();
                    return job;
                }
                if (cfg.DuplicatePolicy == "rename" && string.IsNullOrEmpty(relPath))
                    dest = UniquePath(dest);
            }

            string relKey = string.IsNullOrEmpty(relPath) ? name : relPath;
            string partPath = Net.PartPathFor(dest, fromId, relKey, size, sampleHash);
            string metaPath = partPath + ".meta";
            string expectedMeta = (fromId ?? "") + "|" + size + "|" + (sampleHash ?? "");

            long resumeOffset = 0;
            if (cfg.KeepPartForResume && size > 0 && !string.IsNullOrEmpty(sampleHash) && File.Exists(partPath) && File.Exists(metaPath))
            {
                try
                {
                    string meta = File.ReadAllText(metaPath, Encoding.UTF8).Trim();
                    long pLen = new FileInfo(partPath).Length;
                    if (meta == expectedMeta && pLen > 0 && pLen < size && Net.ComputeSampleHash(partPath) == sampleHash)
                        resumeOffset = pLen;
                }
                catch { resumeOffset = 0; }
            }

            ch.WriteFrameString(EncryptedChannel.FRAME_RESUME, "RESUME " + resumeOffset);
            ns.Flush();
            if (resumeOffset > 0) Log("resume file nhan: " + itemState.DisplayName + " tu " + FormatBytes(resumeOffset) + "/" + FormatBytes(size));
            try { File.WriteAllText(metaPath, expectedMeta, Encoding.UTF8); } catch { }

            bool moved = false;
            bool senderCancelled = false;
            try
            {
                SetTransferState("receive", size > 0 ? (int)Math.Round(resumeOffset * 100.0 / size) : 0, index, total, 0, -1);
                long got = resumeOffset;
                int lastPct = -1;
                long lastUiMs = Environment.TickCount;
                string senderSha = "";
                string sha;

                using (var shaAlg = SHA256.Create())
                using (var fs = new FileStream(partPath,
                    resumeOffset > 0 ? FileMode.Open : FileMode.Create,
                    FileAccess.ReadWrite, FileShare.None, 256 * 1024, FileOptions.SequentialScan))
                {
                    if (resumeOffset > 0)
                    {
                        byte[] rbuf = new byte[256 * 1024];
                        long hRead = 0;
                        while (hRead < resumeOffset)
                        {
                            int n = fs.Read(rbuf, 0, (int)Math.Min(rbuf.Length, resumeOffset - hRead));
                            if (n <= 0) break;
                            shaAlg.TransformBlock(rbuf, 0, n, null, 0);
                            hRead += n;
                        }
                        itemState.BytesDone = resumeOffset;
                        job.BytesDone += resumeOffset;
                    }

                    while (true)
                    {
                        if (job.CancelRequested || itemState.CancelRequested) throw new OperationCanceledException(L.T("Receive cancelled", "Đã hủy nhận file"));
                        byte ft; byte[] fp;
                        if (!ch.ReadFrame(out ft, out fp)) throw new IOException(L.T("Connection lost mid-transfer", "Kết nối đứt giữa chừng"));
                        if (ft == EncryptedChannel.FRAME_CANCEL) { senderCancelled = true; throw new OperationCanceledException(L.T("Sender cancelled", "Bên gửi đã hủy")); }
                        if (ft == EncryptedChannel.FRAME_DATA)
                        {
                            shaAlg.TransformBlock(fp, 0, fp.Length, null, 0);
                            fs.Write(fp, 0, fp.Length);
                            got += fp.Length;
                            itemState.BytesDone = got;
                            job.BytesDone += fp.Length;
                            long ms = Environment.TickCount;
                            int pct = size > 0 ? (int)Math.Round(got * 100.0 / size) : 100;
                            if (pct != lastPct || unchecked(ms - lastUiMs) >= 120 || got == size)
                            {
                                double eta;
                                double bps = meter.Update(job.BytesDone, job.TotalBytes, out eta);
                                job.SpeedBytesPerSec = bps; job.EtaSeconds = eta;
                                lastPct = pct; lastUiMs = ms;
                                SetTransferState("receive", pct, index, total, bps, eta);
                            }
                        }
                        else if (ft == EncryptedChannel.FRAME_EOF)
                        {
                            senderSha = Encoding.UTF8.GetString(fp).Trim();
                            break;
                        }
                    }
                    sha = Net.HashToHex(shaAlg);
                }

                if (got != size) throw new IOException(L.T("Incomplete data (", "Thiếu dữ liệu (") + got + "/" + size + ")");
                if (!string.IsNullOrEmpty(senderSha) && !string.Equals(senderSha, sha, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(L.T("SHA256 mismatch", "SHA256 không khớp"));

                if (File.Exists(dest))
                {
                    if (cfg.DuplicatePolicy == "overwrite") File.Delete(dest);
                    else dest = UniquePath(dest);
                }
                File.Move(partPath, dest);
                moved = true;
                try { if (File.Exists(metaPath)) File.Delete(metaPath); } catch { }
                itemState.DestPath = dest;
                itemState.Status = ItemStatus.Done;
                itemState.BytesDone = size;

                ch.WriteFrameString(EncryptedChannel.FRAME_ACK, "OK " + sha); ns.Flush();
                Log("nhan xong file: " + dest + " from=" + senderDisplay + " size=" + size + " idx=" + index + "/" + total + " [ENC] sha256=" + sha);

                if (!string.IsNullOrEmpty(batchId) && !string.IsNullOrEmpty(relPath))
                {
                    lock (batchRootMap)
                    {
                        int fc = 0; batchFileCount.TryGetValue(batchId, out fc); batchFileCount[batchId] = fc + 1;
                        long bc = 0; batchByteCount.TryGetValue(batchId, out bc); batchByteCount[batchId] = bc + size;
                        if (index == total)
                        {
                            int dc = 0; batchDirCount.TryGetValue(batchId, out dc);
                            FlashOverlayResult(true);
                            PlayNotifSound(false);
                            string rootDest = Path.Combine(recvBaseDir, mappedRoot);
                            AddNotification("receive", mappedRoot + " (" + batchFileCount[batchId] + L.T(" file(s)", " file") + (dc > 0 ? L.T(", " + dc + " empty folder(s)", ", " + dc + " thư mục rỗng") : "") + ")", FormatBytes(batchByteCount[batchId]) + " · 🔒", rootDest, senderDisplay);
                        }
                    }
                }
                else
                {
                    if (index == total) { FlashOverlayResult(true); PlayNotifSound(false); }
                    AddNotification("receive", Path.GetFileName(dest), FormatBytes(size) + " · 🔒", dest, senderDisplay);
                }
                MarkTransferUiDirty();
            }
            catch (OperationCanceledException)
            {
                itemState.Status = ItemStatus.Cancelled;
                itemState.ErrorReason = L.T("Cancelled", "Đã hủy");
                MarkTransferUiDirty();
                throw;
            }
            catch (Exception ex)
            {
                itemState.Status = (job.CancelRequested || itemState.CancelRequested || senderCancelled) ? ItemStatus.Cancelled : ItemStatus.Failed;
                itemState.ErrorReason = itemState.Status == ItemStatus.Cancelled ? L.T("Cancelled", "Đã hủy") : ex.Message;
                MarkTransferUiDirty();
                throw;
            }
            finally
            {
                if (!moved)
                {
                    bool userCancelled = job.CancelRequested || itemState.CancelRequested || senderCancelled;
                    if (userCancelled || !cfg.KeepPartForResume)
                    {
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        try { if (File.Exists(metaPath)) File.Delete(metaPath); } catch { }
                    }
                    else
                    {
                        try { if (File.Exists(partPath)) File.SetLastWriteTimeUtc(partPath, DateTime.UtcNow); } catch { }
                        try { if (File.Exists(metaPath)) File.SetLastWriteTimeUtc(metaPath, DateTime.UtcNow); } catch { }
                        Log("giu .part de Resume sau: " + partPath);
                    }
                }
            }
            return job;
        }

        static string UniquePath(string p)
        {
            if (!File.Exists(p)) return p;
            string dir = Path.GetDirectoryName(p), name = Path.GetFileNameWithoutExtension(p), ext = Path.GetExtension(p);
            for (int i = 1; ; i++) { string c = Path.Combine(dir, name + " (" + i + ")" + ext); if (!File.Exists(c)) return c; }
        }

        // ---- Kham pha UDP (sharedUdp cong 18794!) ----
        void DiscoveryLoop()
        {
            var udp = sharedUdp; if (udp == null) return;
            while (true)
            {
                try
                {
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = udp.Receive(ref ep);
                    string msg = Encoding.UTF8.GetString(data);
                    if (msg == "DROPISLAND_PING" || msg.StartsWith("DROPISLAND_PING "))
                    {
                        string safeName = (cfg.Name ?? Environment.MachineName).Replace(" ", "_");
                        byte[] pong = Encoding.UTF8.GetBytes("DROPISLAND_PONG " + safeName + " " + cfg.Port + " " + cfg.MachineId + " v2");
                        udp.Send(pong, pong.Length, ep);
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_REQ "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 5)
                        {
                            int rPort = cfg.Port; int.TryParse(parts[4], out rPort);
                            string pubA = parts.Length >= 6 ? parts[5].Trim() : "";
                            HandleIncomingPairReq(parts[1], parts[2], parts[3].Replace("_", " "), rPort, ep.Address.ToString(), pubA);
                        }
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_CHAL "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 4) HandleIncomingPairChal(parts[1], parts[2], parts[3].Trim(), ep.Address.ToString());
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_CODE "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 6)
                        {
                            int rPort = cfg.Port; int.TryParse(parts[4], out rPort);
                            HandleIncomingPairCode(parts[1], parts[2], parts[3].Replace("_", " "), rPort, parts[5], ep.Address.ToString());
                        }
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_OK "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 5)
                        {
                            int rPort = cfg.Port; int.TryParse(parts[4], out rPort);
                            string ackProof = parts.Length >= 6 ? parts[5].Trim() : "";
                            HandleIncomingPairOk(parts[1], parts[2], parts[3].Replace("_", " "), rPort, ep.Address.ToString(), ackProof);
                        }
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_ERR "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 4) HandleIncomingPairErr(parts[1], parts[2], parts[3]);
                    }
                    else if (msg.StartsWith("DROPISLAND_PAIR_CANCEL "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 3) HandleIncomingPairCancel(parts[1], parts[2]);
                    }
                    else if (msg.StartsWith("DROPISLAND_PONG "))
                    {
                        var parts = msg.Split(' ');
                        if (parts.Length >= 2)
                        {
                            string rName = parts[1].Replace("_", " ");
                            int rPort = cfg.Port;
                            if (parts.Length >= 3) int.TryParse(parts[2], out rPort);
                            string rId = parts.Length >= 4 ? parts[3].Trim() : "";
                            bool supportsV2 = parts.Length >= 5 && parts[4].Trim().Equals("v2", StringComparison.OrdinalIgnoreCase);
                            if (!string.IsNullOrEmpty(rId) && rId == cfg.MachineId) continue; // bo qua chinh minh
                            if (string.IsNullOrEmpty(rId) && rName == cfg.Name && ep.Address.Equals(IPAddress.Loopback)) continue;

                            string key = string.IsNullOrEmpty(rId) ? ("cfg:" + rName) : rId;
                            bool trusted = IsPeerTrustedId(key, rName);
                            bool isNew = false;
                            lock (peerLock)
                            {
                                if (trusted)
                                {
                                    pendingPeersById.Remove(key);
                                    if (!string.IsNullOrEmpty(rId) && peersById.ContainsKey("cfg:" + rName))
                                        peersById.Remove("cfg:" + rName);
                                    PeerInfo pi;
                                    if (!peersById.TryGetValue(key, out pi))
                                    {
                                        pi = new PeerInfo { Id = key };
                                        peersById[key] = pi;
                                        isNew = true;
                                    }
                                    pi.RawName = rName;
                                    string rHost = ep.Address.ToString();
                                    RouteKind rRoute = RouteHelper.ClassifyHost(rHost);
                                    if (rRoute == RouteKind.Lan)
                                    {
                                        pi.Host = rHost;
                                        pi.LastLanSeenUtc = DateTime.UtcNow;
                                    }
                                    else if (rRoute == RouteKind.Tailscale)
                                    {
                                        // Chi chuyen sang Tailscale neu LAN khong tra loi trong 8s (tranh giat nhan sai khi ca 2 cung song)
                                        if ((DateTime.UtcNow - pi.LastLanSeenUtc).TotalSeconds > 8.0 || string.IsNullOrEmpty(pi.Host))
                                            pi.Host = rHost;
                                    }
                                    else if (string.IsNullOrEmpty(pi.Host))
                                    {
                                        pi.Host = rHost;
                                    }
                                    pi.Port = rPort > 0 ? rPort : cfg.Port;
                                    pi.SupportsV2 = supportsV2;
                                    pi.LastSeenUtc = DateTime.UtcNow;
                                }
                                else
                                {
                                    peersById.Remove(key);
                                    PeerInfo pi;
                                    if (!pendingPeersById.TryGetValue(key, out pi))
                                    {
                                        pi = new PeerInfo { Id = key };
                                        pendingPeersById[key] = pi;
                                        isNew = true;
                                    }
                                    pi.RawName = rName;
                                    string rHost = ep.Address.ToString();
                                    RouteKind rRoute = RouteHelper.ClassifyHost(rHost);
                                    if (rRoute == RouteKind.Lan)
                                    {
                                        pi.Host = rHost;
                                        pi.LastLanSeenUtc = DateTime.UtcNow;
                                    }
                                    else if (rRoute == RouteKind.Tailscale)
                                    {
                                        // Chi chuyen sang Tailscale neu LAN khong tra loi trong 8s (tranh giat nhan sai khi ca 2 cung song)
                                        if ((DateTime.UtcNow - pi.LastLanSeenUtc).TotalSeconds > 8.0 || string.IsNullOrEmpty(pi.Host))
                                            pi.Host = rHost;
                                    }
                                    else if (string.IsNullOrEmpty(pi.Host))
                                    {
                                        pi.Host = rHost;
                                    }
                                    pi.Port = rPort > 0 ? rPort : cfg.Port;
                                    pi.SupportsV2 = supportsV2;
                                    pi.LastSeenUtc = DateTime.UtcNow;
                                }
                            }
                            if (isNew) Log((trusted ? "kham pha may DA GHEP: " : "kham pha may CHO GHEP DOI: ") + rName + " id=" + key + " @ " + ep.Address + ":" + rPort);
                        }
                    }
                }
                catch { if (sharedUdp == null) return; Thread.Sleep(200); }
            }
        }

        void PingLoop()
        {
            byte[] ping = Encoding.UTF8.GetBytes("DROPISLAND_PING");
            while (!appClosing)
            {
                var udp = sharedUdp; if (udp == null) return;
                try { udp.Send(ping, ping.Length, new IPEndPoint(IPAddress.Broadcast, cfg.Port + 1)); } catch { }

                var targets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in cfg.Peers)
                    if (!string.IsNullOrWhiteSpace(kv.Value)) targets[kv.Value.Trim()] = cfg.Port;
                foreach (var kv in cfg.PairedPeers)
                {
                    if (cfg.RevokedIds.Contains(kv.Key)) continue;
                    string[] parts = (kv.Value ?? "").Split('|');
                    string host = parts.Length > 1 ? parts[1].Trim() : "";
                    int port = cfg.Port;
                    if (parts.Length > 2) int.TryParse(parts[2], out port);
                    if (port <= 0) port = cfg.Port;
                    if (!string.IsNullOrEmpty(host) && host != "127.0.0.1") targets[host] = port;
                }
                lock (peerLock)
                {
                    foreach (var p in peersById.Values)
                    {
                        if (!string.IsNullOrEmpty(p.Host) && p.Host != "127.0.0.1") targets[p.Host] = p.Port > 0 ? p.Port : cfg.Port;
                    }
                    foreach (var p in pendingPeersById.Values)
                    {
                        if (!string.IsNullOrEmpty(p.Host) && p.Host != "127.0.0.1") targets[p.Host] = p.Port > 0 ? p.Port : cfg.Port;
                    }
                }
                foreach (var t in targets)
                {
                    try
                    {
                        IPAddress ip = ResolveHostCached(t.Key, false);
                        if (ip != null) udp.Send(ping, ping.Length, new IPEndPoint(ip, t.Value + 1));
                    }
                    catch { }
                }
                Thread.Sleep(3000);
            }
        }

        void PollFullscreen()
        {
            bool fs = false;
            var fg = Win32.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != Handle && fg != Win32.GetDesktopWindow() && fg != Win32.GetShellWindow())
            {
                Win32.RECT r;
                if (Win32.GetWindowRect(fg, out r))
                {
                    var scr = Screen.FromHandle(fg).Bounds;
                    fs = r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom;
                }
            }
            if (fs && !hiddenFullscreen && !userHidden)
            {
                if (Cursor.Position.Y > 2)
                {
                    Visible = false; hiddenFullscreen = true; renderTimer.Stop();
                    if (notifPanel != null && notifPanel.Visible) notifPanel.Hide();
                    if (transferPanel != null && transferPanel.Visible) { transferPanel.Hide(); if (transferUiTimer != null) transferUiTimer.Stop(); }
                    if (statusPill != null && statusPill.Visible) statusPill.Hide();
                    HideSatellites();
                }
            }
            else if (hiddenFullscreen && !userHidden && (!fs || Cursor.Position.Y <= 2))
            {
                Visible = true; hiddenFullscreen = false; lastTickMs = Environment.TickCount; RenderFrame(); renderTimer.Start();
            }
        }

        static string RunKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Run"; } }
        bool IsAutostart() { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("DropIsland") != null; }
        void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("DropIsland", "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue("DropIsland", false);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "DropIslandSingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PillForm(Config.Load()));
            }
        }
    }
}
