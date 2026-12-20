using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SpostaGiochi.Core
{
    /// <summary>Corregge i collegamenti (.lnk) su desktop e menu Start.</summary>
    public static class Shortcuts
    {
        static IEnumerable<string> Folders()
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        }

        static IEnumerable<string> AllShortcuts()
        {
            foreach (var f in Folders().Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)).Distinct())
            {
                var stack = new Stack<string>();
                stack.Push(f);
                while (stack.Count > 0)
                {
                    var dir = stack.Pop();
                    string[] files = new string[0], dirs = new string[0];
                    try { files = Directory.GetFiles(dir, "*.lnk"); dirs = Directory.GetDirectories(dir); }
                    catch { }
                    foreach (var x in files) yield return x;
                    foreach (var d in dirs) stack.Push(d);
                }
            }
        }

        static readonly string[] Props = { "TargetPath", "WorkingDirectory", "IconLocation", "Arguments" };

        public static void Fix(string oldPath, string newPath, UndoLog log)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            object shell = Activator.CreateInstance(type);
            try
            {
                foreach (var file in AllShortcuts())
                {
                    object lnk = null;
                    try
                    {
                        lnk = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
                        var values = Props.ToDictionary(p => p, p => lnk.GetType().InvokeMember(p, BindingFlags.GetProperty, null, lnk, null) as string);
                        if (!values.Values.Any(v => PathUtil.ContainsPath(v, oldPath))) continue;
                        log.SaveFile(file);
                        foreach (var p in Props)
                        {
                            var nv = PathUtil.ReplacePath(values[p], oldPath, newPath);
                            if (nv != values[p])
                                lnk.GetType().InvokeMember(p, BindingFlags.SetProperty, null, lnk, new object[] { nv });
                        }
                        lnk.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                    }
                    catch (MoveException) { throw; }
                    catch { /* collegamento illeggibile: lo salto */ }
                    finally { if (lnk != null) Marshal.ReleaseComObject(lnk); }
                }
            }
            finally { Marshal.ReleaseComObject(shell); }
        }
    }
}
