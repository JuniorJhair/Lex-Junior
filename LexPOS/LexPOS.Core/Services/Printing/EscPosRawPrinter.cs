using System;
using System.Collections.Generic;
using System.Printing;
using System.Runtime.InteropServices;

namespace LexPOS.Core.Services.Printing;

public static class EscPosRawPrinter
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pDocName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pOutputFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string pDataType;
    }

    [DllImport("winspool.Drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartDocPrinter(IntPtr hPrinter, int level, ref DOCINFOW di);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

    public static IReadOnlyList<string> ListInstalledPrinters()
    {
        var result = new List<string>();
        try
        {
            using var server = new LocalPrintServer();
            foreach (var queue in server.GetPrintQueues())
            {
                if (!string.IsNullOrWhiteSpace(queue.Name))
                    result.Add(queue.Name);
            }
        }
        catch
        {
            // Falla segura si el servicio Spooler no está corriendo
        }
        return result;
    }

    public static (bool Success, string? Error) SendRawBytes(string printerName, byte[] payload, string docName = "LexPOS Ticket")
    {
        if (string.IsNullOrWhiteSpace(printerName))
            return (false, "Selecciona una impresora configurada.");
        if (payload == null || payload.Length == 0)
            return (false, "Contenido vacío.");

        IntPtr hPrinter = IntPtr.Zero;
        IntPtr unmanagedPtr = IntPtr.Zero;
        try
        {
            if (!OpenPrinter(printerName, out hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
                return (false, $"No se pudo abrir la impresora '{printerName}'.");

            var docInfo = new DOCINFOW
            {
                pDocName = docName,
                pOutputFile = null,
                pDataType = "RAW"
            };

            if (!StartDocPrinter(hPrinter, 1, ref docInfo))
                return (false, "StartDocPrinter rechazó la impresión RAW.");

            try
            {
                if (!StartPagePrinter(hPrinter))
                    return (false, "StartPagePrinter falló.");

                try
                {
                    unmanagedPtr = Marshal.AllocCoTaskMem(payload.Length);
                    Marshal.Copy(payload, 0, unmanagedPtr, payload.Length);
                    if (!WritePrinter(hPrinter, unmanagedPtr, payload.Length, out int written) || written != payload.Length)
                        return (false, $"Impresión incompleta ({written}/{payload.Length} bytes).");
                }
                finally
                {
                    EndPagePrinter(hPrinter);
                }
            }
            finally
            {
                EndDocPrinter(hPrinter);
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (unmanagedPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(unmanagedPtr);
            if (hPrinter != IntPtr.Zero) ClosePrinter(hPrinter);
        }
    }
}
