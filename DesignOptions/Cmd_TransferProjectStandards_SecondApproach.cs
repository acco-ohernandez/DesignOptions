using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DesignOptions.Common;

namespace DesignOptions
{
    /// <summary>
    /// Second approach to transferring the ACCO project standards: instead of re-implementing
    /// each standard through the API (see <see cref="Cmd_TransferProjectStandards"/>, which
    /// cannot reach line weights, non-shared project parameters, phase graphic overrides...),
    /// this opens Revit's own Manage > Transfer Project Standards dialog and pre-selects the
    /// standards listed in Transfer_Project_Standards.txt. Revit then does the actual
    /// transfer, so every standard behaves exactly as it does when the dialog is used by hand.
    ///
    /// The user still presses OK and answers the Duplicate Types prompt (Overwrite / New Only),
    /// so Revit's native overwrite behaviour applies to every standard.
    ///
    /// <para><b>How the dialog is opened.</b>
    /// <see cref="Execute"/> checks that the active document is a project and that at least
    /// one other project is open (the dialog can only copy from an open project), lets the
    /// user pick the source when several are open, then calls
    /// <c>UIApplication.PostCommand</c> with
    /// <see cref="PostableCommand.TransferProjectStandards"/>. A posted command only runs
    /// after this command has returned to Revit, so nothing can be done to the dialog from
    /// inside Execute: the work is handed to
    /// <see cref="TransferStandardsDialogDriver.RunAsync"/>, which starts a worker thread
    /// BEFORE the command is posted and returns at once.</para>
    ///
    /// <para><b>How the dialog is found.</b>
    /// The dialog (journal id Dialog_Revit_ProjectStandardsList) is a classic Win32/MFC
    /// dialog, window class "#32770", titled "Transfer Project Standards", owned by Revit's
    /// main window. The worker thread polls every 100 ms, for up to
    /// <see cref="DialogTimeout"/>, using <c>EnumWindows</c> for top-level windows that
    /// belong to this process, have that title, are visible, and contain a child button
    /// captioned "Check &amp;None". The button is what identifies the dialog: Revit's ribbon
    /// tooltip and any message box about the command carry the same title. UI Automation is
    /// deliberately not used: it files owned windows under their owner, so searching the
    /// desktop root never finds this dialog.</para>
    ///
    /// <para><b>How the controls are driven.</b>
    /// The dialog's children are enumerated with <c>EnumChildWindows</c> and told apart by
    /// window class: the "Copy from" <c>ComboBox</c>, one owner-drawn <c>ListBox</c> with
    /// strings (an MFC CCheckListBox, 109 rows in Revit 2025), and the <c>Button</c>s
    /// "Check All", "Check None", OK and Cancel. Everything is done with
    /// <c>SendMessage</c> to those handles:
    /// <list type="bullet">
    /// <item><description>Source model: <c>CB_GETCOUNT</c> / <c>CB_GETLBTEXT</c> read the
    /// offered titles (shown with their extension, e.g. "X.rte", while
    /// <see cref="Document.Title"/> has none); if the wanted one is not current,
    /// <c>CB_SETCURSEL</c> selects it and a <c>WM_COMMAND</c> with <c>CBN_SELCHANGE</c> is
    /// sent to the dialog, because setting the selection alone does not notify it and the
    /// list is rebuilt on that notification.</description></item>
    /// <item><description>Clear: <c>BM_CLICK</c> on the "Check None" button unticks every
    /// row. A check list box does not expose its check states to other code, so this is
    /// what makes the next step deterministic.</description></item>
    /// <item><description>Rows: <c>LB_GETCOUNT</c> / <c>LB_GETTEXT</c> read every row's
    /// text. Each wanted name is matched against the rows after dropping case and
    /// punctuation, exactly first, then by prefix ("Viewport Type" finds "Viewport Types"),
    /// with a small alias table for other Revit versions.</description></item>
    /// <item><description>Tick: for each match, <c>LB_SETCURSEL</c> selects the row, then
    /// <c>WM_KEYDOWN</c>, <c>WM_CHAR</c> and <c>WM_KEYUP</c> for <c>VK_SPACE</c> are sent to
    /// the list, which is the keystroke CCheckListBox toggles on. Because the list was just
    /// cleared, one Space means ticked.</description></item>
    /// <item><description>Finally <c>LB_SETTOPINDEX</c> scrolls the list back to the top for
    /// the user's review. OK is never pressed by code.</description></item>
    /// </list></para>
    ///
    /// <para><b>Where the list and the log come from.</b>
    /// <see cref="TransferStandardsList"/> reads Transfer_Project_Standards.txt, one standard
    /// per line: the copy deployed next to the add-in DLL wins, so the list can be edited
    /// without a rebuild, and the copy embedded in the assembly is the fallback. The driver
    /// writes everything it saw (candidate windows, controls, combo options, all rows, each
    /// tick) to <see cref="TransferStandardsDialogDriver.LogPath"/>, a file in Revit's
    /// per-session temp folder. <see cref="Report"/> runs on the worker thread when the
    /// driver finishes and shows a plain message box only if something was not found; its
    /// title is intentionally not "Transfer Project Standards".</para>
    ///
    /// <para>Verified 2026-12-03 in Revit 2025.5 against the ACCO Mechanical Template: all 19
    /// listed standards ticked, nothing else, about 0.5 s after the dialog opened.</para>
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class Cmd_TransferProjectStandards_SecondApproach : IExternalCommand
    {
        private const string LogTag = "[TransferProjectStandards2]";
        private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(20);

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                Debug.WriteLine($"{LogTag} Execute start, target=\"{doc.Title}\"");

                if (doc.IsFamilyDocument)
                {
                    TaskDialog.Show("Transfer Project Standards", "This command only works in a project document.");
                    return Result.Cancelled;
                }

                // The built-in dialog can only copy from another open, non-linked project.
                List<Document> sources = uiapp.Application.Documents
                    .Cast<Document>()
                    .Where(d => !d.IsFamilyDocument && !d.IsLinked && !d.Equals(doc))
                    .ToList();
                Debug.WriteLine($"{LogTag} source candidates={sources.Count}: {string.Join(", ", sources.Select(s => s.Title))}");

                if (sources.Count == 0)
                {
                    TaskDialog td = new TaskDialog("Transfer Project Standards")
                    {
                        MainInstruction = "No other project is open.",
                        MainContent =
                            "Open the model you want to copy standards FROM in this Revit session, " +
                            $"make \"{doc.Title}\" the active model, then run this command again."
                    };
                    td.Show();
                    return Result.Cancelled;
                }

                string sourceTitle = PickSource(sources, out bool cancelled);
                if (cancelled) return Result.Cancelled;

                RevitCommandId commandId = RevitCommandId.LookupPostableCommandId(PostableCommand.TransferProjectStandards);
                if (commandId == null || !uiapp.CanPostCommand(commandId))
                {
                    message = "Revit will not accept the Transfer Project Standards command right now.";
                    return Result.Failed;
                }

                List<string> wanted = TransferStandardsList.Load();
                Debug.WriteLine($"{LogTag} {wanted.Count} standards from {TransferStandardsList.Source}");
                if (wanted.Count == 0)
                {
                    TaskDialog.Show("Transfer Project Standards",
                        $"{TransferStandardsList.Source} lists no standards to transfer.");
                    return Result.Cancelled;
                }

                // The dialog opens only after this command returns, so the automation waits for
                // it on a worker thread and reports back from there.
                Task<TransferStandardsDialogDriver.Outcome> automation =
                    TransferStandardsDialogDriver.RunAsync(wanted, sourceTitle, DialogTimeout);
                automation.ContinueWith(t => Report(t.Result), TaskContinuationOptions.OnlyOnRanToCompletion);

                uiapp.PostCommand(commandId);
                Debug.WriteLine($"{LogTag} posted TransferProjectStandards, source=\"{sourceTitle}\", wanted={wanted.Count}");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"{LogTag} EXCEPTION: {ex}");
                message = ex.Message;
                return Result.Failed;
            }
        }

        /// <summary>
        /// One other project open: use it. Up to four: let the user pick with command links.
        /// More: leave the dialog's own "Copy from" box as it is and say so.
        /// </summary>
        private static string PickSource(List<Document> sources, out bool cancelled)
        {
            cancelled = false;
            if (sources.Count == 1) return sources[0].Title;

            if (sources.Count > 4)
            {
                TaskDialog.Show("Transfer Project Standards",
                    $"{sources.Count} other projects are open. Choose the source model in the dialog's \"Copy from\" box; " +
                    "the standards will be ticked for you.");
                return null;
            }

            TaskDialog td = new TaskDialog("Transfer Project Standards")
            {
                MainInstruction = "Copy standards from which model?",
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            TaskDialogCommandLinkId[] links =
            {
                TaskDialogCommandLinkId.CommandLink1, TaskDialogCommandLinkId.CommandLink2,
                TaskDialogCommandLinkId.CommandLink3, TaskDialogCommandLinkId.CommandLink4
            };
            for (int i = 0; i < sources.Count; i++) td.AddCommandLink(links[i], sources[i].Title);
            // Revit validates the default button when it is set, so it must come after the links exist.
            td.DefaultButton = TaskDialogResult.CommandLink1;

            TaskDialogResult result = td.Show();
            int index = result - TaskDialogResult.CommandLink1;
            if (index < 0 || index >= sources.Count)
            {
                cancelled = true;
                return null;
            }
            return sources[index].Title;
        }

        /// <summary>
        /// Runs on the worker thread once the dialog has been driven. Revit API calls are off
        /// limits here, so only a plain message box is shown, and only when something needs
        /// the user's attention; a clean run leaves them looking at the ticked dialog.
        /// </summary>
        private static void Report(TransferStandardsDialogDriver.Outcome outcome)
        {
            Debug.WriteLine($"{LogTag} automation done: found={outcome.DialogFound} source={outcome.SourceSelected} " +
                            $"checked={outcome.Checked.Count} notFound={outcome.NotFound.Count} problems={outcome.Problems.Count}");

            if (outcome.NotFound.Count == 0 && outcome.Problems.Count == 0) return;

            List<string> lines = new List<string>();
            if (outcome.Problems.Count > 0) lines.AddRange(outcome.Problems);
            if (outcome.NotFound.Count > 0)
            {
                lines.Add("");
                lines.Add("Not offered by the dialog, tick these by hand if they exist:");
                lines.AddRange(outcome.NotFound.Select(n => "  - " + n));
            }
            if (outcome.Checked.Count > 0)
            {
                lines.Add("");
                lines.Add($"{outcome.Checked.Count} standards were ticked.");
            }
            lines.Add("");
            lines.Add("Details were written to:");
            lines.Add(TransferStandardsDialogDriver.LogPath);

            try
            {
                // Not "Transfer Project Standards": the driver looks for windows with that title.
                System.Windows.Forms.MessageBox.Show(
                    string.Join(Environment.NewLine, lines),
                    "Transfer Standards 2 - automation report",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    outcome.DialogFound ? System.Windows.Forms.MessageBoxIcon.Information : System.Windows.Forms.MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"{LogTag} could not show the report: {ex.Message}");
            }
        }

        internal static PushButtonData GetButtonData()
        {
            string buttonInternalName = "btnTransferProjectStandards2";
            string buttonTitle = "Transfer Standards 2";

            Common.ButtonDataClass myButtonData = new Common.ButtonDataClass(
                buttonInternalName,
                buttonTitle,
                MethodBase.GetCurrentMethod().DeclaringType?.FullName,
                Properties.Resources.TransferStandards_32x32,
                Properties.Resources.TransferStandards_16x16,
                Properties.Resources.TransferStandards_Dark_32x32,
                Properties.Resources.TransferStandards_Dark_16x16,
                "Opens Revit's built-in Transfer Project Standards dialog, picks the other open model as the source, " +
                "clicks \"Check None\" and ticks the ACCO standards for you. Review the list, then press OK and " +
                "choose Overwrite.");

            return myButtonData.Data;
        }
    }
}
