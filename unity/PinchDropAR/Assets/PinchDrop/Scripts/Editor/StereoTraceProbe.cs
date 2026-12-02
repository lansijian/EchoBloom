using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// R273/R276: XR stereo capability probe.
    ///
    /// R276 correction. R275 claimed the question "does Rokid's Android runtime
    /// implement MultiPass?" could only be answered on the device. That was too
    /// strong. XRSettings.stereoRenderingMode is a RUNTIME property that reports the
    /// stereo mode the XR subsystem actually adopted, not the serialized field the
    /// build wrote. Verified by symbol presence in this Unity install:
    ///   UnityEngine.VRModule.dll      has get_stereoRenderingMode
    ///   (no module)                   has set_stereoRenderingMode  -> read-only
    /// So comparing configured (OpenXRSettings.m_renderMode) against effective
    /// (XRSettings.stereoRenderingMode) separates the two cases:
    ///   configured=MultiPass, effective=MultiPass   -> runtime accepts it
    ///   configured=MultiPass, effective=SinglePass* -> runtime ignored/fell back
    /// That is decidable without glasses, and it downgrades R275's "unverifiable".
    ///
    /// Sight is still required for the last question (do the two eyes receive
    /// DIFFERENT images). A runtime can report MultiPass and still submit identical
    /// eye textures. So this probe answers "was the mode accepted", not "is there
    /// parallax". Two separate claims.
    ///
    /// Also measures eye separation via Camera.GetStereoViewMatrix for both eyes,
    /// which is the API the self-render fallback (feed per-eye matrices to the UGS
    /// compute kernel) would need. Presence is confirmed in UnityEngine.CoreModule.dll.
    ///
    /// Usage:
    ///   edit mode     Unity -batchmode -quit -executeMethod ...StereoTraceProbe.Run
    ///   play mode     Unity -batchmode -projectPath ... -executeMethod ...PlayModeSmokeTest.Run
    ///                 (prints the effective/configured pair on the first frames)
    /// Result: stereo_probe_result.txt
    /// </summary>
    public static class StereoTraceProbe
    {
        const string ResultFile = "stereo_probe_result.txt";

        public static void Run()
        {
            var proj = Path.GetDirectoryName(Application.dataPath);
            var resultPath = Path.Combine(proj, ResultFile);
            var lines = new List<string>();

            lines.Add("R273/R276 XR stereo capability probe");
            lines.Add("");
            lines.Add("unityVersion=" + Application.unityVersion);
            lines.Add("appIsPlaying=" + Application.isPlaying);

            string configured = ReadRenderMode();
            lines.Add("configured_renderMode=" + configured);

            // Effective mode only exists once an XR subsystem has started.
            // In batchmode edit mode nothing starts, so this reads the enum default
            // and must NOT be interpreted as evidence. It is recorded for shape only.
            string effective = "n/a";
            bool deviceActive = false;
            try
            {
                effective = XRSettings.stereoRenderingMode.ToString();
                deviceActive = XRSettings.isDeviceActive;
            }
            catch (Exception ex)
            {
                effective = "err:" + ex.GetType().Name;
            }
            lines.Add("effective_stereoRenderingMode=" + effective);
            lines.Add("xrDeviceActive=" + deviceActive);
            lines.Add("xrDeviceName=" + XRSettings.loadedDeviceName);
            lines.Add("eyeTextureWxH=" + XRSettings.eyeTextureWidth + "x" + XRSettings.eyeTextureHeight);

            int displayCount = 0;
            try
            {
                var displays = new List<XRDisplaySubsystem>();
                SubsystemManager.GetSubsystems(displays);
                displayCount = displays.Count;
            }
            catch (Exception ex)
            {
                lines.Add("GetSubsystems(XRDisplaySubsystem) failed: " + ex.GetType().Name);
            }
            lines.Add("xrDisplaySubsystemCount=" + displayCount);

            // Per-eye matrices: the API a self-render fallback needs.
            var cam = Camera.main;
            if (cam != null)
            {
                lines.Add("");
                lines.Add("camera=" + cam.name + " stereoEnabled=" + cam.stereoEnabled);
                try
                {
                    var vL = cam.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                    var vR = cam.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                    var pL = cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
                    lines.Add("  left  viewPos=" + vL.GetColumn(3).ToString("F4") + " proj00=" + pL.m00.ToString("F5"));
                    lines.Add("  right viewPos=" + vR.GetColumn(3).ToString("F4"));
                    float sep = (vR.GetColumn(3) - vL.GetColumn(3)).magnitude;
                    lines.Add("  eyeSeparationMin=" + sep.ToString("F5"));
                    lines.Add("  eyesGeometryDiffer=" + (sep > 1e-4f));
                }
                catch (Exception ex)
                {
                    lines.Add("  per-eye matrix probe failed: " + ex.GetType().Name);
                }
            }
            else
            {
                lines.Add("");
                lines.Add("camera=<null> (no Camera.main in this context)");
            }

            lines.Add("");
            lines.Add("== interpretation ==");
            bool cfgMulti = configured != null && configured.Contains("MultiPass");
            bool effMulti = effective != null && effective.Contains("MultiPass");
            lines.Add("configured_is_MultiPass=" + cfgMulti);
            lines.Add("effective_is_MultiPass=" + effMulti);
            lines.Add("MODE_ACCEPTED_BY_RUNTIME=" + (cfgMulti && effMulti));
            lines.Add("note_1=configured/effective can only disagree once an XR runtime is running;");
            lines.Add("note_2=in batchmode edit mode neither value is live evidence;");
            lines.Add("note_3=even mode=MultiPass takes two eyes with different view matrices,");
            lines.Add("note_4= and that is what eyeSeparationMin>0 above measures.");

            lines.Add("");
            lines.Add("cameras:");
            foreach (var c in Camera.allCameras)
            {
                lines.Add("  " + c.name
                    + " target=" + (c.targetTexture == null ? "backbuffer" : "RT")
                    + " px=" + c.pixelWidth + "x" + c.pixelHeight
                    + " proj00=" + c.projectionMatrix.m00.ToString("F4"));
            }

            File.WriteAllLines(resultPath, lines);
            foreach (var l in lines) Debug.Log("[StereoProbe] " + l);
            EditorApplication.Exit(0);
        }

        static string ReadRenderMode()
        {
            try
            {
                var oxType = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
                    .FirstOrDefault(t => t.Name == "OpenXRSettings");
                if (oxType == null) return "type-not-found";

                var prop = oxType.GetProperty("Instance");
                if (prop == null) return "prop-not-found";
                var inst = prop.GetValue(null);
                if (inst == null) return "instance-null";

                var rmProp = oxType.GetProperty("renderMode");
                if (rmProp == null) return "renderMode-prop-not-found";
                var rm = rmProp.GetValue(inst);
                return rm == null ? "null" : rm.ToString();
            }
            catch (Exception ex)
            {
                return "err:" + ex.GetType().Name;
            }
        }
    }
}
