using System;
using System.Collections.Generic;
using Rokid.UXR.Interaction;
using UnityEngine;

namespace PinchDrop
{
    sealed class NativeHandPanel : MonoBehaviour
    {
        static readonly SkeletonIndexFlag[] Joints = {
            SkeletonIndexFlag.PALM, SkeletonIndexFlag.WRIST,
            SkeletonIndexFlag.THUMB_TIP, SkeletonIndexFlag.INDEX_FINGER_TIP
        };
        readonly List<Vector3> vertices = new List<Vector3>();
        readonly List<Vector2> uv = new List<Vector2>();
        readonly List<int> triangles = new List<int>();
        readonly GameObject[,] markers = new GameObject[2, 4];
        Mesh mesh;
        Material textMaterial;
        Material jointMaterial;
        GameObject panel;
        float nextText;
        float nextError;
        string previous;
        PinchSceneController scene;

        void Start()
        {
            var template = Resources.Load<Material>("HUDText");
            var atlas = Resources.Load<Texture2D>("M92Ascii");
            if (!template || !atlas) return;
            atlas.filterMode = FilterMode.Point;
            textMaterial = new Material(template) { mainTexture = atlas, renderQueue = 3001 };
            jointMaterial = new Material(template) { mainTexture = Texture2D.whiteTexture, color = Color.cyan };
            panel = new GameObject("EchoBloom native hand status");
            panel.transform.SetParent(transform, false);
            panel.transform.localPosition = new Vector3(-0.36f, 0.23f, 1.15f);
            mesh = new Mesh { name = "Native hand status text" };
            mesh.MarkDynamic();
            panel.AddComponent<MeshFilter>().sharedMesh = mesh;
            panel.AddComponent<MeshRenderer>().sharedMaterial = textMaterial;
            scene = FindObjectOfType<PinchSceneController>();
        }

        void LateUpdate()
        {
            if (!panel) return;
            string mode = DeviceDiagnostics.CurrentMode;
            bool detail = mode == "input";
            bool controller = mode == "controller";
            bool spatial = PinchSceneController.ParseSpatialMode(mode, out var spatialMode);
            var input = PinchInputState.Instance;
            panel.SetActive(detail || controller || spatial);
            bool guideTips = mode == "game" && scene && scene.RightTutorialMarkers;
            UpdateJoints((detail || guideTips) && input ? input : null, guideTips);
            if (!panel.activeSelf || Time.unscaledTime < nextText) return;
            nextText = Time.unscaledTime + 0.2f;
            string state = NativeHandReadiness.Status;
            if (input && NativeHandReadiness.GestureActive)
            {
                if (input.NativeLeft == "POSE_REJECTED" || input.NativeRight == "POSE_REJECTED") state = "INPUT_BRIDGE_REJECTED";
                else if (input.Right.TrackingValid || input.Left.TrackingValid) state = "HAND_TRACKED";
                if (input.Right.TrackingValid && input.CurrentRightHint == PinchInputModel.GestureHint.Pinch) state = "PINCH_DETECTED";
                if (input.Right.TrackingValid && input.CurrentRightHint == PinchInputModel.GestureHint.OpenPinch) state = "RELEASE_DETECTED";
            }
            if (spatial && scene)
            {
                var camera = transform;
                var fwd = SpatialStage.HorizontalForward(camera.rotation);
                var profileId = scene.PlacementSceneId;
                var loaded = scene.PlacementRenderer;
                var stage = scene.Stage;
                SplatSceneLoader.TryGetStaging(profileId ?? "", out var profile);
                SetText($"{mode}  {profileId}\n{NativeHandReadiness.Glass} XR {NativeHandReadiness.XrRunning} GEST {NativeHandReadiness.GestureActive}\n" +
                    $"CAM {camera.position:F2} FLAT {fwd:F2}\n" +
                    (input && input.Right.TrackingValid ? $"HAND {input.Right.Position:F2} D {Vector3.Distance(input.Right.Position,camera.position):F2}\n" : "HAND UNTRACKED\n") +
                    (loaded ? $"PTS {scene.PlacementPointCount} P90 {profile?.radius:F2} P95 {profile?.p95:F2}\n" : "ASSET WAITING\n") +
                    (scene.HasStage ? $"LOCAL {stage.LocalCenter:F2}  WORLD {loaded.TransformPoint(stage.LocalCenter):F2}\nSTAGE {stage.Center:F2}\nSCALE {stage.Scale:F3} D {stage.Distance:F2}\n" : "") +
                    $"{scene.Phase} {scene.PlacementProgress:P0}");
            }
            else if (controller) SetText("INPUT SOURCE: CONTROLLER DIAGNOSTIC\nPHASE " + (scene ? scene.Phase.ToString() : "NONE"));
            else if (!detail) SetText(state);
            else SetText($"{state}\nBUILD {Application.buildGUID}\nGLASS {NativeHandReadiness.Glass}\n" +
                $"XR {NativeHandReadiness.XrRunning} CAMERA {NativeHandReadiness.CameraGranted}\n" +
                $"MODULE {NativeHandReadiness.Module} SDK {NativeHandReadiness.GestureInitialized} ACTIVE {NativeHandReadiness.GestureActive}\n" +
                (input ? $"L {Describe(input.Left, input.CurrentLeftHint)}\nR {Describe(input.Right, input.CurrentRightHint)}\n" : "") +
                (scene ? $"PHASE {scene.Phase}\n{scene.LastModelDecision}" : ""));
        }

        static string Describe(PinchInputModel hand, PinchInputModel.GestureHint hint) =>
            $"{(hand.TrackingValid ? "YES" : "NO")} {hint} {hand.DistanceRaw:F3}M +{hand.EnterCount}/-{hand.ExitCount}";

        void SetText(string value)
        {
            if (value == previous) return;
            previous = value;
            vertices.Clear();
            uv.Clear();
            triangles.Clear();
            int column = 0, row = 0;
            foreach (char raw in value.ToUpperInvariant())
            {
                if (raw == '\n') { row++; column = 0; continue; }
                if (column >= 60) continue;
                char c = raw < 32 || raw > 126 ? '?' : raw;
                if (c != ' ')
                {
                    int cell = c - 32;
                    float u0 = cell % 16 / 16f, v0 = (5 - cell / 16) / 6f;
                    const float step = 0.012f, height = 0.020f;
                    float x = column * step, y = -row * height;
                    int i = vertices.Count;
                    vertices.Add(new Vector3(x, y - height, 0)); uv.Add(new Vector2(u0, v0));
                    vertices.Add(new Vector3(x, y, 0)); uv.Add(new Vector2(u0, v0 + 1f / 6f));
                    vertices.Add(new Vector3(x + step, y, 0)); uv.Add(new Vector2(u0 + 1f / 16f, v0 + 1f / 6f));
                    vertices.Add(new Vector3(x + step, y - height, 0)); uv.Add(new Vector2(u0 + 1f / 16f, v0));
                    triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
                    triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
                }
                column++;
            }
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
        }

        void UpdateJoints(PinchInputState input, bool rightTipsOnly)
        {
            for (int side = 0; side < 2; side++)
            {
                var hand = side == 0 ? HandType.LeftHand : HandType.RightHand;
                var model = input ? (side == 0 ? input.Left : input.Right) : null;
                bool tracked = model != null && model.TrackingValid && input.NativeFrameFresh;
                for (int i = 0; i < Joints.Length; i++)
                {
                    if (tracked && (!rightTipsOnly || (side == 1 && i >= 2)))
                    {
                        try
                        {
                            var pose = GesEventInput.Instance.GetSkeletonPose(Joints[i], hand);
                            if (PinchInputState.ValidNativePose(pose))
                            {
                                if (!markers[side, i])
                                {
                                    var point = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                                    point.name = $"Hand diagnostic {hand} {Joints[i]}";
                                    Destroy(point.GetComponent<Collider>());
                                    point.transform.localScale = Vector3.one * 0.014f;
                                    point.GetComponent<Renderer>().sharedMaterial = jointMaterial;
                                    markers[side, i] = point;
                                }
                                markers[side, i].transform.position = pose.position;
                                markers[side, i].SetActive(true);
                                continue;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (Time.unscaledTime >= nextError)
                            {
                                nextError = Time.unscaledTime + 5f;
                                Debug.LogWarning($"[PinchFSM] skeleton read failed: {ex}");
                            }
                        }
                    }
                    if (markers[side, i]) markers[side, i].SetActive(false);
                }
            }
        }

        void OnDestroy()
        {
            foreach (var point in markers) if (point) Destroy(point);
            if (mesh) Destroy(mesh);
            if (textMaterial) Destroy(textMaterial);
            if (jointMaterial) Destroy(jointMaterial);
        }
    }
}
