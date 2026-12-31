using System.Runtime.InteropServices;
using System.Text;

namespace Apap.Windows;

// A windowed program has no console of its own, so the encoding its output is read with belongs to the caller.
public static class CallerConsole
{
    private const int Parent = -1;

    /// <summary>UTF-8 when the caller has no console.</summary>
    public static Encoding Encoding()
    {
        if (!AttachConsole(Parent)) return new UTF8Encoding(false);
        try
        {
            int page = (int)GetConsoleOutputCP();
            return page is 0 or 65001 ? new UTF8Encoding(false) :
                CodePagesEncodingProvider.Instance.GetEncoding(page) ?? new UTF8Encoding(false);
        }
        finally { FreeConsole(); }
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int process);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern uint GetConsoleOutputCP();
}
