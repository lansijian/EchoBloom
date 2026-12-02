using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    public static class EnvAudit
    {
        const string ResultFile = "env_audit_result.txt";

        public static void Run()
        {
            var proj = Path.GetDirectoryName(Application.dataPath);
            var resultPath = Path.Combine(proj, ResultFile);
            var lines = new List<string>();
            lines.Add("Rokid UXREnvFix rule audit");

            Type hostType = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts;
                try { ts = asm.GetTypes(); } catch { continue; }
                foreach (var t in ts)
                {
                    if (t.Name == "UXREnvFix") { hostType = t; break; }
                }
                if (hostType != null) break;
            }

            if (hostType == null)
            {
                lines.Add("FAIL: UXREnvFix not found");
                File.WriteAllLines(resultPath, lines);
                EditorApplication.Exit(1);
                return;
            }

            var baseType = hostType.GetNestedType("FixItem", BindingFlags.NonPublic);
            var items = new List<Type>();
            foreach (var t in hostType.GetNestedTypes(BindingFlags.NonPublic))
            {
                if (t == baseType) continue;
                if (baseType != null && baseType.IsAssignableFrom(t)) items.Add(t);
            }

            lines.Add("host=" + hostType.FullName);
            lines.Add("base=" + (baseType != null));
            lines.Add("derived=" + items.Count);

            int failed = 0;
            foreach (var t in items)
            {
                try
                {
                    object inst = null;
                    foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (c.GetParameters().Length == 1) { inst = c.Invoke(new object[] { MessageType.Warning }); break; }
                    }
                    if (inst == null) { lines.Add(t.Name + ": SKIP no ctor"); continue; }

                    var mv = t.GetMethod("IsValid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    var mf = t.GetMethod("IsFixable", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (mv == null) { lines.Add(t.Name + ": SKIP no IsValid"); continue; }

                    bool valid = (bool)mv.Invoke(inst, null);
                    bool fixable = mf != null && (bool)mf.Invoke(inst, null);
                    if (valid) lines.Add(t.Name + ": PASS");
                    else { failed++; lines.Add(t.Name + ": FAIL fixable=" + fixable); }
                }
                catch (Exception ex)
                {
                    var e = ex.InnerException != null ? ex.InnerException : ex;
                    lines.Add(t.Name + ": ERROR " + e.GetType().Name + " " + e.Message);
                }
            }

            lines.Add("SUMMARY: " + failed + " of " + items.Count + " violated");
            File.WriteAllLines(resultPath, lines);
            foreach (var l in lines) Debug.Log("[EnvAudit] " + l);
            EditorApplication.Exit(failed == 0 ? 0 : 1);
        }
    }
}
