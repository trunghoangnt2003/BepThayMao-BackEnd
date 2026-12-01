using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Bepthaymao.PrinterBridge;

[SupportedOSPlatform("windows")]
internal static partial class WindowsRawPrinter
{
    public static void Send(string printer, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(printer) || printer.Contains('\\')) throw new InvalidOperationException("Chọn máy in USB cục bộ.");
        if (OpenPrinter(printer, out nint handle, 0) == 0) throw LastError();
        try { SendOpened(handle, bytes); }
        finally { _ = ClosePrinter(handle); }
    }

    private static void SendOpened(nint handle, byte[] bytes)
    {
        nint title = Marshal.StringToCoTaskMemUni("Phiếu Bếp Thầy Mão");
        nint raw = Marshal.StringToCoTaskMemUni("RAW");
        nint data = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            DocInfo document = new(title, 0, raw);
            if (StartDocPrinter(handle, 1, ref document) == 0) throw LastError();
            try
            {
                Marshal.Copy(bytes, 0, data, bytes.Length);
                if (StartPagePrinter(handle) == 0) throw LastError();
                if (WritePrinter(handle, data, bytes.Length, out int written) == 0 || written != bytes.Length) throw LastError();
                if (EndPagePrinter(handle) == 0 || EndDocPrinter(handle) == 0) throw LastError();
            }
            catch
            {
                _ = AbortPrinter(handle);
                throw;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(data);
            Marshal.FreeCoTaskMem(raw);
            Marshal.FreeCoTaskMem(title);
        }
    }

    private static Win32Exception LastError() => new(Marshal.GetLastPInvokeError());

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfo(nint title, nint file, nint kind)
    {
        public nint Title = title;
        public nint File = file;
        public nint Kind = kind;
    }

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int OpenPrinter(string name, out nint handle, nint defaults);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int ClosePrinter(nint handle);
    [LibraryImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true)]
    private static partial int StartDocPrinter(nint handle, int level, ref DocInfo document);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int StartPagePrinter(nint handle);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int WritePrinter(nint handle, nint bytes, int count, out int written);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int EndPagePrinter(nint handle);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int EndDocPrinter(nint handle);
    [LibraryImport("winspool.drv", SetLastError = true)] private static partial int AbortPrinter(nint handle);
}
