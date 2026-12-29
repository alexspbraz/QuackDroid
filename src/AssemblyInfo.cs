using System.Runtime.InteropServices;

// A dll planted beside the portable exe must not be loaded in place of Windows' own.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
