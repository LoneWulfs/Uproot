// Fake uninstaller. Like NSIS, it hands over to a helper process and exits at once. It leaves files and settings behind.
using System.Diagnostics; using System.Threading; using Microsoft.Win32;
static class P
{
    static void Main(string[] a)
    {
        if (a.Length > 0 && a[0] == "cancel") return;
        if (a.Length > 0 && a[0] == "child") { Thread.Sleep(2000); Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZzUprootDummy", false); return; }
        Process.Start(Process.GetCurrentProcess().MainModule.FileName, "child");
    }
}
