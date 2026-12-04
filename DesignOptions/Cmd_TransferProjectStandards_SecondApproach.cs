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
    /// this posts Revit's own Manage > Transfer Project Standards command and drives its
    /// dialog with Win32 messages: pick the source model, click "Check None", tick the
    /// standards listed in Transfer_Project_Standards.txt (the copy next to the DLL, or the
    /// embedded one).
    ///
    /// The user still presses OK and answers the Duplicate Types prompt (Overwrite / New Only),
    /// so Revit's native overwrite behaviour applies to every standard.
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
                CommonButtons = TaskDialogCommonButtons.Cancel,
                DefaultButton = TaskDialogResult.CommandLink1
            };
            TaskDialogCommandLinkId[] links =
            {
                TaskDialogCommandLinkId.CommandLink1, TaskDialogCommandLinkId.CommandLink2,
                TaskDialogCommandLinkId.CommandLink3, TaskDialogCommandLinkId.CommandLink4
            };
            for (int i = 0; i < sources.Count; i++) td.AddCommandLink(links[i], sources[i].Title);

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
