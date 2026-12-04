using DesignOptions.Common;
using DesignOptions.Forms;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

using static System.Net.Mime.MediaTypeNames;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.ToolTip;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.TrayNotify;



namespace DesignOptions
{
// Temporary notes:
//   Alternative exploration: UI Automation(Windows Accessibility / FlaUI)
//If you strictly need to use Revit's native Overwrite behavior on complex system settings without writing custom API mapping for each category, you can automate the dialog itself:

//Trigger the built-in command using UIApplication.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.TransferProjectStandards)).

//Hook the dialog using the UIApplication.DialogBoxShowing event or a background Windows UI Automation listener(such as System.Windows.Automation or the FlaUI NuGet package).

//Manipulate the controls:

//Click the "Check None" button.

//Locate the Win32 ListBox / CheckListBox control containing the standards.

//Iterate through the list items and toggle the checkboxes whose text matches your target group.
    [Transaction(TransactionMode.Manual)]
    public class Cmd_TransferProjectStandards_SecondApproach : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;




            return Result.Succeeded;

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
                "This will open the built-in Transfer Project Standards dialog, " +
                "click the 'Check None' button " +
                "and select the desired standards.");

            return myButtonData.Data;
        }
    }
}
