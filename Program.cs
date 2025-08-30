using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Diagnostics;
using System.Linq;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

class Config {
    public GarenaConfig Garena { get; set; } = new();
    public Creds Credentials { get; set; } = new();
    public int TimeoutSec { get; set; } = 30;
}
class GarenaConfig {
    public string ExePath { get; set; } = "";
    public string MainWindowTitleLike { get; set; } = "Garena";
}
class Creds { public string Username { get; set; } = ""; public string Password { get; set; } = ""; }

class Program {
    static readonly Random Rng = new(); // sleep 3–5s

    static int Main() {
        try {
            var cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText("appsettings.json"))!;
            var exe = ResolveGarenaPath(cfg.Garena.ExePath);

            Console.WriteLine($"DEBUG: Launching -> {exe}");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true };
            Process.Start(psi);
            SleepJitter(); // —— nghỉ sau khi launch

            using var automation = new UIA3Automation();

            // TÌM CỬA SỔ GARENA TRÊN DESKTOP
            Console.WriteLine("DEBUG: Locating Garena root on desktop...");
            var root = WaitGarenaRootOnDesktop(
                automation,
                new[] { cfg.Garena.MainWindowTitleLike, "Your Ultimate Game Platform", "Garena" },
                cfg.TimeoutSec
            ) ?? throw new Exception("Không tìm thấy cửa sổ Garena trên Desktop.");

            Console.WriteLine($"DEBUG: Found root: Name='{root.Name}', ControlType={root.ControlType}");
            SleepJitter(); // —— nghỉ sau khi tìm thấy root

            // LẤY CÁC EDIT HIỂN THỊ
            var allEdits = root.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit))
                               .Where(e => !e.IsOffscreen)
                               .OrderBy(e => e.BoundingRectangle.Top)
                               .ToArray();
            Console.WriteLine($"DEBUG: Visible Edit count = {allEdits.Length}");
            if (allEdits.Length < 2) throw new Exception("Không tìm thấy đủ ô nhập liệu.");

            // TÌM CHECKBOX "REMEMBER PASSWORD" LÀM MỐC
            var checkboxes = root.FindAllDescendants(cf => cf.ByControlType(ControlType.CheckBox));
            AutomationElement? remember = checkboxes.FirstOrDefault(cb => {
                var n = (cb.Name ?? "").Trim().ToLowerInvariant();
                return n.Contains("remember password") || n.Contains("ghi nhớ mật khẩu");
            });

            // PASSWORD = edit đứng ngay TRƯỚC checkbox trong cùng parent (nếu có)
            AutomationElement? passEdit = null;
            if (remember != null) {
                var parent = remember.Parent;
                if (parent != null) {
                    var kids = parent.FindAllChildren();
                    int idx = Array.FindIndex(kids, k => k.Equals(remember));
                    for (int i = idx - 1; i >= 0; i--) {
                        if (kids[i].ControlType == ControlType.Edit) { passEdit = kids[i]; break; }
                    }
                    Console.WriteLine("DEBUG: Password resolved by anchor = " + (passEdit != null));
                }
            }
            // Fallback
            if (passEdit == null) {
                passEdit = allEdits.FirstOrDefault(e => SafeIsPassword(e) || NameContains(e, "password"))
                           ?? allEdits.Last();
                Console.WriteLine("DEBUG: Password resolved by fallback.");
            }

            // USERNAME = edit ngay TRÊN password
            var userEdit = FindEditJustAbove(allEdits, passEdit, maxGap: 150, minOverlapRatio: 0.35)
                           ?? allEdits.FirstOrDefault(e => e != passEdit && !SafeIsPassword(e))
                           ?? allEdits.First();

            if (userEdit == null || passEdit == null)
                throw new Exception("Không xác định được ô Username/Password.");

            Console.WriteLine($"DEBUG: USER top={userEdit.BoundingRectangle.Top} | PASS top={passEdit.BoundingRectangle.Top}");
            SleepJitter(); // —— nghỉ trước khi gõ

            // USERNAME
            Console.WriteLine("DEBUG: Typing username via keyboard...");
            ClickAndType(userEdit, cfg.Credentials.Username);
            SleepJitter(); // —— nghỉ giữa 2 bước gõ

            // PASSWORD
            Console.WriteLine("DEBUG: Typing password via keyboard...");
            ClickAndType(passEdit, cfg.Credentials.Password);
            SleepJitter(); // —— nghỉ trước khi submit

            // SUBMIT
            Console.WriteLine("DEBUG: Pressing ENTER to submit...");
            Keyboard.Press(VirtualKeyShort.RETURN);
            Keyboard.Release(VirtualKeyShort.RETURN);

            Console.WriteLine("✅ Submitted login (ENTER).");
            Thread.Sleep(3000);
            return 0;
        }
        catch (Exception ex) {
            Console.Error.WriteLine("❌ " + ex.Message);
            return 1;
        }
    }

    // ---- Helpers ----

    static void SleepJitter(int minMs = 3000, int maxMs = 5000) {
        Thread.Sleep(Rng.Next(minMs, maxMs + 1));
    }

    static bool SafeIsPassword(AutomationElement e) {
        try { return e.Properties.IsPassword.Value; } catch { return false; }
    }
    static bool NameContains(AutomationElement e, string keyword) {
        var n = (e.Name ?? "").Trim();
        return n.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // NEW: click đúng tâm control để chắc chắn caret nhảy sang ô đó
    static void ClickCenter(AutomationElement el) {
        var r = el.BoundingRectangle;
        var p = new System.Drawing.Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
        FlaUI.Core.Input.Mouse.MoveTo(p);
        Thread.Sleep(80);
        FlaUI.Core.Input.Mouse.Click();
        Thread.Sleep(100);
    }

    // Gõ: CLICK → FOCUS → Ctrl+A → Delete → type (gõ hơi chậm cho ổn định)
    static void ClickAndType(AutomationElement edit, string text) {
        ClickCenter(edit);     // <<— thêm click cứng
        try { edit.Focus(); } catch { }
        Thread.Sleep(120);

        Keyboard.Press(VirtualKeyShort.CONTROL);
        Keyboard.Press(VirtualKeyShort.KEY_A);
        Keyboard.Release(VirtualKeyShort.KEY_A);
        Keyboard.Release(VirtualKeyShort.CONTROL);
        Thread.Sleep(60);

        Keyboard.Press(VirtualKeyShort.DELETE);
        Keyboard.Release(VirtualKeyShort.DELETE);
        Thread.Sleep(100);

        foreach (var ch in text) {
            Keyboard.Type(ch.ToString());
            Thread.Sleep(25);
        }
        Thread.Sleep(120);
    }

    static AutomationElement? FindEditJustAbove(AutomationElement[] edits, AutomationElement target, double maxGap, double minOverlapRatio) {
        var t = target.BoundingRectangle;
        double tTop = t.Top, tLeft = t.Left, tRight = t.Right;

        AutomationElement? best = null;
        double bestGap = double.MaxValue;

        foreach (var e in edits) {
            if (e.Equals(target)) continue;
            var r = e.BoundingRectangle;
            if (r.Bottom > tTop) continue; // phải nằm trên

            var overlap = Math.Min(r.Right, tRight) - Math.Max(r.Left, tLeft);
            var minWidth = Math.Max(1.0, Math.Min(r.Width, t.Width));
            var overlapRatio = overlap / minWidth;
            if (overlapRatio < minOverlapRatio) continue;

            var gap = tTop - r.Bottom;
            if (gap >= 0 && gap <= maxGap && gap < bestGap) {
                bestGap = gap;
                best = e;
            }
        }
        return best;
    }

    static AutomationElement? WaitGarenaRootOnDesktop(UIA3Automation a, string[] titleHints, int timeoutSec) {
        var deadline = DateTime.Now.AddSeconds(timeoutSec);
        while (DateTime.Now < deadline) {
            try {
                var desktop = a.GetDesktop();
                foreach (var el in desktop.FindAllChildren()) {
                    var name = (el.Name ?? "").Trim();
                    if (!string.IsNullOrEmpty(name) &&
                        titleHints.Any(h => name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0))
                        return el;
                }
            } catch { }
            Thread.Sleep(300);
        }
        return null;
    }

    static string ResolveGarenaPath(string configuredPath) {
        try {
            if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
                return configuredPath;

            var roots = new[] {
                @"C:\Program Files\Garena",
                @"C:\Program Files (x86)\Garena",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (var r in roots) {
                if (!string.IsNullOrEmpty(r) && Directory.Exists(r)) {
                    foreach (var f in Directory.EnumerateFiles(r, "Garena.exe", SearchOption.AllDirectories))
                        return f;
                }
            }

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var lnk = Path.Combine(desktop, "Garena.lnk");
            if (File.Exists(lnk)) return lnk;

            throw new FileNotFoundException("Không tìm thấy Garena.exe. Hãy cập nhật Garena.ExePath trong appsettings.json.");
        }
        catch (Exception ex) {
            throw new FileNotFoundException("Lỗi khi dò Garena.exe: " + ex.Message);
        }
    }
}
