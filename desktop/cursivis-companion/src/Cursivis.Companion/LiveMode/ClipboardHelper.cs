#nullable disable

namespace Cursivis.Companion.LiveMode;

using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;

[SupportedOSPlatform("windows")]
internal static class ClipboardHelper
{
    public sealed class Snapshot
    {
        internal DataObject Data { get; init; }
    }

    public static string GetText()
    {
        string result = null;
        var thread = new Thread(() => result = GetClipboardText());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return result ?? "";
    }

    internal static DataObject PrivateText(string text)
    {
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        ExcludeFromHistory(data);
        return data;
    }

    private static void ExcludeFromHistory(DataObject data)
    {
        foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing",
                     "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            data.SetData(format, false, new MemoryStream(new byte[sizeof(uint)]));
    }

    public static bool SetText(string text)
    {
        var success = false;
        var thread = new Thread(() =>
        {
            try
            {
                Clipboard.SetDataObject(PrivateText(text), true, 3, 40);
                success = true;
            }
            catch (ExternalException) { }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return success;
    }

    public static Snapshot Capture()
    {
        Snapshot snapshot = null;
        var thread = new Thread(() =>
        {
            try
            {
                var source = Clipboard.GetDataObject();
                var copy = new DataObject();
                foreach (var format in source?.GetFormats(false) ?? [])
                {
                    try
                    {
                        var value = source.GetData(format, false);
                        if (value != null)
                            copy.SetData(format, value);
                    }
                    catch { }
                }
                ExcludeFromHistory(copy);
                snapshot = new Snapshot { Data = copy };
            }
            catch { }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return snapshot;
    }

    public static bool Restore(Snapshot snapshot)
    {
        if (snapshot?.Data == null)
            return false;
        var success = false;
        var thread = new Thread(() =>
        {
            try
            {
                Clipboard.SetDataObject(snapshot.Data, true);
                success = true;
            }
            catch { }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return success;
    }

    private static string GetClipboardText()
    {
        if (!OpenClipboard(IntPtr.Zero))
            return "";
        try
        {
            var handle = GetClipboardData(13);
            if (handle == IntPtr.Zero)
                return "";
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return "";
            try { return Marshal.PtrToStringUni(pointer) ?? ""; }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }



    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();

    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint f);


    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);

}
