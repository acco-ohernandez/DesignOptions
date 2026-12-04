This add-in supports Revit 2023 through 2027 (2020-2022 were dropped on 2026-12-03). To add a Revit version, add a "Debug RNN" / "Release RNN" pair to the csproj Configurations and the .slnx, plus a PropertyGroup for it in the csproj.
In order to build for Revit 2025 or 2026 you need the .NET 8 SDK; Revit 2027 needs the .NET 10 SDK.
To do so, go to the following link and download the .Net 8 SDK: 
	https://dotnet.microsoft.com/download/dotnet/8.0

The template copies built code to a sub-folder in the Revit Addins folder.
The sub-folder is named after the add-in assembly name and contains the add-in manifest file and the add-in assembly.
The .addin file is automatically updated with the correct path to the add-in assembly.

Template Change log
3.0 - Added support for Revit 2025
3.1 
3.2 
3.3 - Added R20 build config, fixed error in Command2.cs, added ButtonDataClass
3.4 - Added CopyLocalLockFileAssemblies property to .csproj file
3.5 - Added support for Revit 2026