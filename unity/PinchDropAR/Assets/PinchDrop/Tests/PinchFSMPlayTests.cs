using System.Collections;
using System.Reflection;
using NUnit.Framework;
using Rokid.UXR.Interaction;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PinchDrop.Tests
{
    /// <summary>
    /// R1/R2 end-to-end acceptance in the EDITOR PLAY MODE: gesture injection via
    /// GesImplementation.ProcessData (same real path as GestureMockInEditor):
    /// load Main.unity -> Pinch -> Gather -> OpenPinch -> Reveal -> Shown (splat scene active).
    ///
    /// R313 GATE: these are PLAY-MODE tests and must never be executed under EditMode.
    /// Nothing here is safe in edit mode - SetUp calls SceneManager.LoadSceneAsync, which throws
    /// "This can only be used during play mode" and reports the class as two FAILED tests rather
    /// than as tests that do not apply. A red result that means "wrong platform" trains people to
    /// ignore red results, which is the same failure this project already paid for twice (a probe
    /// that could not attach after R295, and an A/B harness empty since R284).
    /// So the mode is checked explicitly and the tests IGNORE themselves instead.
    /// </summary>
    public class PinchFSMPlayTests
    {
        const string MainScene = "Assets/PinchDrop/Scenes/Main.unity";

        // R313: EditMode runs must skip, not fail. EditMode is what check_project.ps1 and the
        // -runTests EditMode invocation use; play-mode entry is asynchronous and needs a real
        // player loop, which batchmode edit does not have.
        static void RequiresPlayMode()
        {
            if (UnityEngine.Application.isPlaying) return;
            Assert.Ignore("PlayMode-only test: set input, load Main.unity and sim the player loop. " +
                          "Skipped under EditMode, which cannot run it (SceneManager.LoadSceneAsync " +
                          "throws outside play mode). Run with -testPlatform PlayMode.");
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            RequiresPlayMode();
            if (SceneManager.GetActiveScene().name != "Main")
            {
                var op = SceneManager.LoadSceneAsync(MainScene);
                Assert.IsNotNull(op, "Main.unity 必须已注册进 EditorBuildSettings（SceneBuilder.RegisterScenesInBuild）");
                while (!op.isDone) yield return null;
            }
            yield return null;
        }

        static GestureBean Bean(GestureType t) => new GestureBean
        {
            hand_type = (int)HandType.RightHand,
            gesture_type = (int)t,
            hand_orientation = 1,
            position = new Vector3(0f, 1.2f, 0f),
            rotation = Quaternion.identity,
            pinchDistance = t == GestureType.Pinch ? 0.02f : 0.12f,
        };

        static void Feed(Component impl, GestureType t)
        {
            var mi = impl.GetType().GetMethod("ProcessData",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(mi, "ProcessData 反射失败");
            mi.Invoke(impl, new object[] { new GestureBean[] { Bean(t) }, 1 });
        }

        [UnityTest]
        public IEnumerator Pinch_Gather_OpenPinch_Reveal_Shown()
        {
            var ctrl = Object.FindObjectOfType<PinchDrop.PinchSceneController>();
            Assert.IsNotNull(ctrl, "Main.unity 缺少 PinchSceneController");

            var ges = GesEventInput.Instance;
            Assert.IsNotNull(ges, "GesEventInput 单例不可用");
            if (!ges.gameObject.activeInHierarchy) ges.gameObject.SetActive(true);
            ges.Initialize(null); // 与 InputModuleManager 等价的最小初始化
            var mock = ges.GetComponent<GestureMockInEditor>();
            if (mock != null) mock.enabled = false; // 关掉鼠标 mock，改由测试精确喂手势
            Component impl = null;
            foreach (var c in ges.GetComponents<Component>())
                if (c != null && c.GetType().Name == "GesImplementation") { impl = c; break; }
            Assert.IsNotNull(impl, "GesImplementation 不在 GesEventInput 同物体上");

            // 初始：ShowPhoto
            Assert.AreEqual(PinchDrop.PinchSceneController.PinchPhase.ShowPhoto, ctrl.Phase, "初始应为 ShowPhoto");

            // 捏合 → Gather
            Feed(impl, GestureType.Pinch);
            yield return null;
            Assert.AreEqual(PinchDrop.PinchSceneController.PinchPhase.Gather, ctrl.Phase, "Pinch 应触发 Gather");

            // 张开 → Reveal
            Feed(impl, GestureType.OpenPinch);
            yield return null;
            Assert.AreEqual(PinchDrop.PinchSceneController.PinchPhase.Reveal, ctrl.Phase, "OpenPinch 应触发 Reveal");
            Assert.IsTrue(ctrl.splatScene.activeSelf, "Reveal 时 splatScene 应激活");
            Assert.Less(ctrl.splatScene.transform.localScale.x, 1f, "Reveal 起始应从小尺度绽放");

            // 等待绽放完成
            yield return new WaitForSeconds(ctrl.revealDuration + 0.5f);
            Assert.AreEqual(PinchDrop.PinchSceneController.PinchPhase.Shown, ctrl.Phase, "应进入 Shown");
            Assert.That(ctrl.splatScene.transform.localScale.x, Is.EqualTo(1f).Within(0.01f), "绽放完成后尺度应为 1");

            // 复位（编辑器 R 键）
            ctrl.SendMessage("SetPhase", PinchDrop.PinchSceneController.PinchPhase.ShowPhoto);
            yield return null;
            Assert.AreEqual(PinchDrop.PinchSceneController.PinchPhase.ShowPhoto, ctrl.Phase);
        }

        [UnityTest]
        public IEnumerator MultiScene_Variants_Exist()
        {
            var ctrl = Object.FindObjectOfType<PinchDrop.PinchSceneController>();
            Assert.IsNotNull(ctrl);
            Assert.GreaterOrEqual(ctrl.splatSceneVariants.Length, 2, "至少两个场景变体（waterfall/autumn）");
            foreach (var v in ctrl.splatSceneVariants)
                Assert.IsNotNull(v, "场景变体引用为空");
            yield return null;
        }
    }
}
