using UnityEngine;
using Rokid.UXR.Interaction;

namespace PinchDrop
{
    /// <summary>
    /// R1 手势探针：屏幕打印手势类型/掌心位姿/捏合距离/事件流，验证 UXR 手势链路。
    /// 编辑器下 SDK 自动挂 GestureMockInEditor 模拟数据；真机（YodaOS-Master）读真实数据。
    /// </summary>
    public class GestureProbe : MonoBehaviour
    {
        private string _lastEvent = "-";
        private float _eventTime;
        private int _frames;
        private float _fpsTimer, _fps;

        private readonly HandType[] _hands = { HandType.RightHand, HandType.LeftHand };

        void OnEnable()
        {
            GesEventInput.OnGesClick += h => Log($"CLICK  {h}");
            GesEventInput.OnHandPress += h => Log($"PRESS  {h}");
            GesEventInput.OnHandRelease += h => Log($"RELEASE {h}");
            GesEventInput.OnTrackedSuccess += h => Log($"TRACKED {h}");
            GesEventInput.OnTrackedFailed += h => Log($"LOST   {h}");
        }

        private void Log(string msg)
        {
            _lastEvent = msg;
            _eventTime = Time.time;
            Debug.Log($"[GestureProbe] {msg}");
        }

        void Update()
        {
            _frames++;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 0.5f) { _fps = _frames / _fpsTimer; _frames = 0; _fpsTimer = 0f; }
        }

        void OnGUI()
        {
            var title = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold };
            var body = new GUIStyle(GUI.skin.label) { fontSize = 24 };
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(20, 20, 900, 470), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.Label(new Rect(40, 30, 900, 40), $"[PinchDrop R1] FPS: {_fps:F0}", title);
            int y = 80;
            foreach (var h in _hands)
            {
                var ges = GesEventInput.Instance.GetGestureType(h);
                var pose = GesEventInput.Instance.GetHandPose(h);
                var wrist = GesEventInput.Instance.GetSkeletonPose(SkeletonIndexFlag.WRIST, h);
                float pd = GesEventInput.Instance.GetPinchDistance(h);
                var ori = GesEventInput.Instance.GetHandOrientation(h);
                GUI.Label(new Rect(40, y, 880, 36),
                    $"{h}: ges={ges}  pinch={pd:F3}m  ori={ori}", body);
                GUI.Label(new Rect(40, y + 38, 880, 36),
                    $"   hand=({pose.position.x:F2},{pose.position.y:F2},{pose.position.z:F2})  " +
                    $"wrist=({wrist.position.x:F2},{wrist.position.y:F2},{wrist.position.z:F2})", body);
                y += 95;
            }
            GUI.Label(new Rect(40, y + 10, 880, 36),
                $"last: {_lastEvent}   ({Time.time - _eventTime:F1}s ago)", body);
        }
    }
}
