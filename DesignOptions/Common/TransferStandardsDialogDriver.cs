using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DesignOptions.Common
{
    /// <summary>
    /// Drives Revit's own Transfer Project Standards dialog (journal id
    /// Dialog_Revit_ProjectStandardsList) with plain Win32 messages. Meant to be started just
    /// before the built-in command is posted: it waits on a worker thread for the dialog,
    /// picks the source model in the "Copy from" box, clicks "Check None" and ticks only the
    /// wanted standards.
    ///
    /// The dialog is a classic MFC dialog (#32770) owned by Revit's main window: a "Copy
    /// from" ComboBox, an owner-drawn ListBox with strings (CCheckListBox), and "Check All" /
    /// "Check None" / OK / Cancel buttons. UI Automation does not list owned windows under the
    /// desktop root, which is why this works on window handles instead.
    ///
    /// OK is deliberately left to the user, so they can review the selection and answer
    /// Revit's Duplicate Types prompt (Overwrite / New Only) themselves.
    ///
    /// Everything it sees is also written to <see cref="LogPath"/>.
    /// </summary>
    internal static class TransferStandardsDialogDriver
    {
        private const string LogTag = "[TransferDialogDriver]";

        /// <summary>Window titles the dialog has been seen with, matched case-insensitively.</summary>
        private static readonly string[] DialogTitles = { "Transfer Project Standards", "Select Items To Copy" };

        /// <summary>
        /// Names the built-in dialog uses when they differ from the names in
        /// Transfer_Project_Standards.txt (compared normalised). Revit 2025 matches every
        /// name in that file directly; this is here for other versions.
        /// </summary>
        private static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Viewport Type", new[] { "Viewport Types" } },
        };

        public static string LogPath => Path.Combine(Path.GetTempPath(), "DesignOptions_TransferDialogDriver.log");

        internal sealed class Outcome
        {
            public bool DialogFound;
            public bool SourceSelected;
            public List<string> Checked { get; } = new List<string>();
            public List<string> NotFound { get; } = new List<string>();
            public List<string> Problems { get; } = new List<string>();
            public List<string> DialogItems { get; } = new List<string>();
        }

        /// <summary>
        /// Starts watching for the dialog on a worker thread. Call this BEFORE posting the
        /// command; the dialog only opens once the external command has returned to Revit.
        /// </summary>
        public static Task<Outcome> RunAsync(IList<string> wanted, string sourceTitle, TimeSpan timeout)
        {
            return Task.Run(() => Run(wanted, sourceTitle, timeout));
        }

        private static Outcome Run(IList<string> wanted, string sourceTitle, TimeSpan timeout)
        {
            Outcome outcome = new Outcome();
            StringBuilder log = new StringBuilder();
            Action<string> note = s =>
            {
                Debug.WriteLine($"{LogTag} {s}");
                log.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
            };

            try
            {
                note($"waiting up to {timeout.TotalSeconds:0}s for the dialog, source=\"{sourceTitle}\", wanted={wanted.Count}");
                IntPtr dialog = WaitForDialog(timeout, note);
                if (dialog == IntPtr.Zero)
                {
                    outcome.Problems.Add($"Revit's Transfer Project Standards dialog did not appear within {timeout.TotalSeconds:0} seconds.");
                    return outcome;
                }
                outcome.DialogFound = true;

                List<IntPtr> controls = ChildWindows(dialog);
                note($"dialog hwnd=0x{dialog.ToInt64():X} controls: " +
                     string.Join(" | ", controls.Select(c => $"{ClassName(c)} \"{WindowText(c)}\"")));

                IntPtr list = controls.FirstOrDefault(c => ClassName(c) == "ListBox");
                IntPtr combo = controls.FirstOrDefault(c => ClassName(c) == "ComboBox");
                IntPtr checkNone = controls.FirstOrDefault(c => ClassName(c) == "Button" && Normalize(WindowText(c)) == "checknone");

                if (!string.IsNullOrWhiteSpace(sourceTitle))
                {
                    if (combo == IntPtr.Zero)
                        outcome.Problems.Add("The \"Copy from\" box was not found; check the source model in the dialog yourself.");
                    else
                        outcome.SourceSelected = SelectSource(dialog, combo, sourceTitle, outcome, note);
                }

                if (checkNone == IntPtr.Zero)
                {
                    outcome.Problems.Add("The \"Check None\" button was not found; standards that were already ticked stay ticked.");
                }
                else
                {
                    SendMessage(checkNone, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                    note("clicked \"Check None\"");
                    Thread.Sleep(150);
                }

                if (list == IntPtr.Zero)
                {
                    outcome.Problems.Add("The list of standards was not found in the dialog.");
                    return outcome;
                }

                List<string> items = ListItems(list);
                outcome.DialogItems.AddRange(items);
                note($"list hwnd=0x{list.ToInt64():X} with {items.Count} rows: {string.Join(" | ", items)}");

                foreach (string want in wanted)
                {
                    int index = FindItem(items, want);
                    if (index < 0)
                    {
                        outcome.NotFound.Add(want);
                        note($"NOT FOUND in dialog: \"{want}\"");
                        continue;
                    }

                    // Select the row, then Space as TranslateMessage would deliver it: this is
                    // what CCheckListBox toggles on. "Check None" cleared every row first, so
                    // one Space means ticked.
                    SendMessage(list, LB_SETCURSEL, new IntPtr(index), IntPtr.Zero);
                    SendMessage(list, WM_KEYDOWN, new IntPtr(VK_SPACE), IntPtr.Zero);
                    SendMessage(list, WM_CHAR, new IntPtr(VK_SPACE), IntPtr.Zero);
                    SendMessage(list, WM_KEYUP, new IntPtr(VK_SPACE), IntPtr.Zero);
                    outcome.Checked.Add(items[index]);
                    note($"ticked [{index}] \"{items[index]}\" for \"{want}\"");
                }

                // Leave the list scrolled to the top for the user's review.
                SendMessage(list, LB_SETTOPINDEX, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                outcome.Problems.Add(ex.Message);
                note($"EXCEPTION: {ex}");
            }
            finally
            {
                try { File.WriteAllText(LogPath, log.ToString()); }
                catch (Exception ex) { Debug.WriteLine($"{LogTag} could not write {LogPath}: {ex.Message}"); }
            }
            return outcome;
        }

        // ---------------------------------------------------------------- finding the dialog

        /// <summary>
        /// Polls this process's top-level windows for a visible dialog with the right title
        /// that contains a "Check None" button. Other windows share the title (the ribbon
        /// tooltip, message boxes about the command), so the button is what identifies it.
        /// </summary>
        private static IntPtr WaitForDialog(TimeSpan timeout, Action<string> note)
        {
            uint pid = (uint)Process.GetCurrentProcess().Id;
            Stopwatch clock = Stopwatch.StartNew();
            HashSet<string> rejected = new HashSet<string>();

            while (clock.Elapsed < timeout)
            {
                foreach (IntPtr window in TopLevelWindows(pid))
                {
                    string title = WindowText(window);
                    if (!DialogTitles.Any(t => title.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)) continue;

                    bool visible = IsWindowVisible(window);
                    bool hasCheckNone = ChildWindows(window).Any(c => ClassName(c) == "Button" && Normalize(WindowText(c)) == "checknone");
                    if (visible && hasCheckNone) return window;

                    string why = $"\"{title}\" hwnd=0x{window.ToInt64():X} class={ClassName(window)} visible={visible} hasCheckNone={hasCheckNone}";
                    if (rejected.Add(why)) note("candidate rejected for now: " + why);
                }
                Thread.Sleep(100);
            }

            note("timed out; this process's top-level windows now: " +
                 string.Join(" | ", TopLevelWindows(pid).Where(IsWindowVisible).Select(w => $"\"{WindowText(w)}\" ({ClassName(w)})")));
            return IntPtr.Zero;
        }

        private static int FindItem(IList<string> items, string wanted)
        {
            List<string> candidates = new List<string> { wanted };
            if (Aliases.TryGetValue(wanted, out string[] aliases)) candidates.AddRange(aliases);

            foreach (string candidate in candidates)
            {
                string key = Normalize(candidate);
                for (int i = 0; i < items.Count; i++)
                    if (Normalize(items[i]) == key) return i;
            }
            foreach (string candidate in candidates)
            {
                // "Viewport Type" -> "Viewport Types"
                string key = Normalize(candidate);
                for (int i = 0; i < items.Count; i++)
                    if (Normalize(items[i]).StartsWith(key, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        // ---------------------------------------------------------------- acting on controls

        private static bool SelectSource(IntPtr dialog, IntPtr combo, string sourceTitle, Outcome outcome, Action<string> note)
        {
            string key = Normalize(sourceTitle);
            List<string> options = ComboItems(combo);
            int current = SendMessage(combo, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero).ToInt32();
            note($"\"Copy from\" offers: {string.Join(" | ", options)} (current={current})");

            int index = options.FindIndex(o => Matches(o, key));
            if (index < 0)
            {
                outcome.Problems.Add($"\"{sourceTitle}\" was not offered in the \"Copy from\" box; pick the source model yourself.");
                return false;
            }
            if (index == current)
            {
                note($"source already \"{options[index]}\"");
                return true;
            }

            // CB_SETCURSEL does not notify the dialog, so tell it the selection changed the
            // way the control would, and give Revit a moment to rebuild the list.
            SendMessage(combo, CB_SETCURSEL, new IntPtr(index), IntPtr.Zero);
            int controlId = GetDlgCtrlID(combo);
            SendMessage(dialog, WM_COMMAND, new IntPtr((CBN_SELCHANGE << 16) | (controlId & 0xFFFF)), combo);
            Thread.Sleep(400);
            note($"source set to \"{options[index]}\"");
            return true;
        }

        // ---------------------------------------------------------------- Win32 helpers

        private static List<IntPtr> TopLevelWindows(uint pid)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint owner);
                if (owner == pid) result.Add(h);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static List<IntPtr> ChildWindows(IntPtr parent)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumChildWindows(parent, (h, l) => { result.Add(h); return true; }, IntPtr.Zero);
            return result;
        }

        private static List<string> ListItems(IntPtr list)
        {
            int count = SendMessage(list, LB_GETCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
            List<string> items = new List<string>(Math.Max(count, 0));
            for (int i = 0; i < count; i++)
            {
                int length = SendMessage(list, LB_GETTEXTLEN, new IntPtr(i), IntPtr.Zero).ToInt32();
                StringBuilder sb = new StringBuilder(Math.Max(length, 0) + 1);
                SendMessage(list, LB_GETTEXT, new IntPtr(i), sb);
                items.Add(sb.ToString());
            }
            return items;
        }

        private static List<string> ComboItems(IntPtr combo)
        {
            int count = SendMessage(combo, CB_GETCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
            List<string> items = new List<string>(Math.Max(count, 0));
            for (int i = 0; i < count; i++)
            {
                int length = SendMessage(combo, CB_GETLBTEXTLEN, new IntPtr(i), IntPtr.Zero).ToInt32();
                StringBuilder sb = new StringBuilder(Math.Max(length, 0) + 1);
                SendMessage(combo, CB_GETLBTEXT, new IntPtr(i), sb);
                items.Add(sb.ToString());
            }
            return items;
        }

        private static string WindowText(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ClassName(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>Lower-case letters and digits only, so "Check &amp;None" becomes "checknone".</summary>
        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        /// <summary>Document titles show with their extension in the dialog ("X.rte"), Document.Title without.</summary>
        private static bool Matches(string shown, string normalizedWanted)
        {
            string n = Normalize(shown);
            if (n == normalizedWanted) return true;
            foreach (string ext in new[] { "rvt", "rte", "rfa" })
                if (n == normalizedWanted + ext || normalizedWanted == n + ext) return true;
            return false;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const uint WM_CHAR = 0x0102;
        private const uint WM_COMMAND = 0x0111;
        private const uint BM_CLICK = 0x00F5;
        private const uint CB_GETCOUNT = 0x0146;
        private const uint CB_GETCURSEL = 0x0147;
        private const uint CB_GETLBTEXT = 0x0148;
        private const uint CB_GETLBTEXTLEN = 0x0149;
        private const uint CB_SETCURSEL = 0x014E;
        private const int CBN_SELCHANGE = 1;
        private const uint LB_SETCURSEL = 0x0186;
        private const uint LB_GETTEXT = 0x0189;
        private const uint LB_GETTEXTLEN = 0x018A;
        private const uint LB_GETCOUNT = 0x018B;
        private const uint LB_SETTOPINDEX = 0x0197;
        private const int VK_SPACE = 0x20;

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, StringBuilder lParam);
    }
}
