using System;
using System.Collections.Generic;
using Rokid.UXR.Interaction;
using UnityEngine;

namespace PinchDrop
{
    sealed class SpatialCalibrationOverlay : MonoBehaviour
    {
        PinchSceneController scene;
        readonly List<LineRenderer> lines = new List<LineRenderer>();
        readonly List<Material> materials = new List<Material>();
        readonly List<Texture2D> colors = new List<Texture2D>();
        Material template;
        float nextLog;

        public void SetScene(PinchSceneController value)
        {
            scene = value;
            template = Resources.Load<Material>("HUDText");
        }

        void LateUpdate()
        {
            if (!scene || !template) return;
            var renderer = scene.PlacementRenderer;
            var camera = Camera.main;
            if (!renderer || !camera || !renderer.gameObject.activeInHierarchy)
            {
                foreach (var line in lines) line.enabled = false;
                return;
            }
            if (!SplatSceneLoader.TryGetStaging(scene.PlacementSceneId ?? "", out var profile)) return;
            var local = scene.HasStage ? scene.Stage.LocalCenter : new Vector3(profile.center[0], profile.center[1], profile.center[2]);
            var origin = renderer.TransformPoint(local);
            float depthSign = scene.HasStage ? scene.Stage.DepthSign : 1f;
            Vector3 rx = renderer.TransformVector(Vector3.right).normalized * 0.22f;
            Vector3 uy = renderer.TransformVector(Vector3.up).normalized * 0.22f;
            Vector3 fz = renderer.TransformVector(Vector3.forward * depthSign).normalized * 0.3f;
            SetLine(0, 0.008f, Color.red, origin, origin + rx);
            SetLine(1, 0.008f, Color.green, origin, origin + uy);
            SetLine(2, 0.008f, Color.blue, origin, origin + fz);
            SetLine(3, 0.007f, Color.blue, origin + fz * 0.72f + rx * 0.17f, origin + fz, origin + fz * 0.72f - rx * 0.17f);
            SetLine(4, 0.007f, Color.yellow, origin - uy * 0.10f - rx * 0.5f, origin - uy * 0.10f + rx * 0.5f);
            if (scene.HasStage && (scene.PlacementMode == SpatialRevealMode.PalmToStage ||
                                   scene.PlacementMode == SpatialRevealMode.SpatialReveal))
            {
                SetLine(5, 0.006f, Color.magenta, scene.Stage.Palm - Vector3.up * 0.025f, scene.Stage.Palm + Vector3.up * 0.025f);
                SetLine(6, 0.006f, Color.cyan, scene.Stage.Center - Vector3.up * 0.055f, scene.Stage.Center + Vector3.up * 0.055f);
            }
            var ext = profile.extent;
            bool fixture = scene.UsesAxisFixture;
            if (ext != null && ext.Length == 3)
            {
                var half = fixture ? new Vector3(0.25f, 0.25f, 0.12f) : new Vector3(ext[0], ext[1], ext[2]);
                var a = renderer.TransformPoint(local + new Vector3(-half.x, -half.y, -half.z));
                var b = renderer.TransformPoint(local + new Vector3(half.x, -half.y, -half.z));
                var c = renderer.TransformPoint(local + new Vector3(half.x, -half.y, half.z));
                var d = renderer.TransformPoint(local + new Vector3(-half.x, -half.y, half.z));
                SetLine(7, 0.006f, Color.white, a, b, c, d, a);
                Vector3 up = renderer.TransformVector(Vector3.up * (half.y * 2));
                SetLine(8, 0.006f, Color.white, a, a + up, b + up, c + up, c, c + up, d + up, d, d + up, a + up);
                SetLine(9, 0.006f, Color.white, b, b + up);
                if (fixture) SetLine(10, 0.012f, Color.yellow, origin + rx + uy * 0.2f, origin + rx + uy * 0.8f, origin + rx * 1.25f + uy * 0.8f);
            }
            if (Time.unscaledTime < nextLog) return;
            nextLog = Time.unscaledTime + 2f;
            var cam = camera.transform;
            Debug.Log($"[PinchFSM] spatial probe mode={scene.PlacementMode} scene={scene.PlacementSceneId} " +
                      $"head={cam.position:F4}/{cam.rotation:F4} cameraForward={cam.forward:F4} flat={SpatialStage.HorizontalForward(cam.rotation):F4} " +
                      $"rig={(cam.parent ? cam.parent.localToWorldMatrix.ToString() : "root")} centerLocal={local:F4} centerWorld={origin:F4} " +
                      $"target={(scene.HasStage ? scene.Stage.Center.ToString("F4") : "n/a")} rot={renderer.rotation:F4} scale={renderer.lossyScale:F4} " +
                      $"points={scene.PlacementPointCount} r90={profile.radius:F3} r95={profile.p95:F3} progress={scene.PlacementProgress:F2} phase={scene.Phase}");
            var input = PinchInputState.Instance;
            if (!input || !input.NativeFrameFresh || !input.Right.TrackingValid) return;
            try
            {
                var sdk = GesEventInput.Instance;
                var raw = sdk.GetHandPose(HandType.RightHand);
                var wrist = sdk.GetSkeletonPose(SkeletonIndexFlag.WRIST, HandType.RightHand);
                var palm = sdk.GetSkeletonPose(SkeletonIndexFlag.PALM, HandType.RightHand);
                var tip = sdk.GetSkeletonPose(SkeletonIndexFlag.INDEX_FINGER_TIP, HandType.RightHand);
                Debug.Log($"[PinchFSM] hand frame raw={raw.position:F4}/{raw.rotation:F4} world={input.Right.Position:F4} " +
                          $"cameraLocal={cam.InverseTransformPoint(input.Right.Position):F4} distance={Vector3.Distance(cam.position,input.Right.Position):F3} " +
                          $"palm={palm.position:F4} wrist={wrist.position:F4} tip={tip.position:F4}");
            }
            catch (Exception ex) { Debug.LogWarning($"[PinchFSM] spatial hand sample unavailable: {ex.Message}"); }
        }

        void SetLine(int index, float width, Color color, params Vector3[] points)
        {
            while (lines.Count <= index) lines.Add(null);
            if (!lines[index])
            {
                var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                texture.SetPixel(0, 0, color);
                texture.Apply(false, true);
                colors.Add(texture);
                var material = new Material(template) { mainTexture = texture };
                materials.Add(material);
                var line = new GameObject("Spatial ruler").AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                line.sharedMaterial = material;
                line.widthMultiplier = width;
                line.useWorldSpace = true;
                lines[index] = line;
            }
            var target = lines[index];
            target.enabled = true;
            target.positionCount = points.Length;
            target.SetPositions(points);
        }

        void OnDestroy()
        {
            foreach (var material in materials) Destroy(material);
            foreach (var texture in colors) Destroy(texture);
        }
    }
}
