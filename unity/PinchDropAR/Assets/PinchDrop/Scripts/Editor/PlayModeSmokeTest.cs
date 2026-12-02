using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// 播放模式冒烟测试入口（R269 简化版）。
    ///
    /// 为什么长这样：batchmode 下 <c>EditorApplication.playModeStateChanged</c> 的 EnteredPlayMode
    /// 实测不触发、<c>EditorApplication.update</c> 在播放期间也不派发，Editor 侧无法驱动帧计数与退出。
    /// 所以这里只负责"打开场景 + 进入播放模式"，真正的校验由运行时探针
    /// <see cref="PinchDrop.RokidInputProbe"/> 完成（[RuntimeInitializeOnLoadMethod] +
    /// MonoBehaviour.Update 是确定会跑的），判定结果写到环境变量 PINCH_SMOKE_RESULT 指定的文件。
    /// 调用方（tools/run_playmode_smoke.ps1）在固定秒数后结束 Unity 进程，再读该文件。
    ///
    /// 用法（由 tools/run_playmode_smoke.ps1 包装，自动设置两个环境变量）：
    ///   Unity -batchmode -projectPath ... -executeMethod PinchDrop.EditorTools.PlayModeSmokeTest.Run
    /// 注意**不要加 -quit**：EnterPlaymode 是异步的，-quit 会让 Unity 在进入播放模式前就退出。
    /// </summary>
    public static class PlayModeSmokeTest
    {
        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var resultPath = Path.Combine(proj, "playmode_smoke_result.txt");
            File.WriteAllText(resultPath, "RUNNING");
            Environment.SetEnvironmentVariable("PINCH_SMOKE", "1");
            Environment.SetEnvironmentVariable("PINCH_SMOKE_RESULT", resultPath);

            EditorSceneManager.OpenScene("Assets/PinchDrop/Scenes/Main.unity", OpenSceneMode.Single);
            Debug.Log("[PlayModeSmoke] scene opened, entering play mode... (result -> " + resultPath + ")");
            EditorApplication.EnterPlaymode();
        }
    }
}
