using NUnit.Framework;
using UnityEngine;

namespace PinchDrop.Tests
{
    /// <summary>
    /// M7 (§6 左右手切换): FSM-level proof that ONLY the right-hand model drives transitions.
    /// PinchSceneController binds to PinchInputState.FsmHand (= Right); a left-hand pinch or
    /// palm must never move the FSM, while the identical right-hand input does. The controller
    /// is instantiated in EditMode with null scene references - every SetPhase touchpoint is
    /// null-guarded (photoCard/gatherParticles/splatScene/memoryNodes/sfx), so the phase logic
    /// runs standalone. Event handlers are invoked via reflection exactly as the replay would.
    /// </summary>
    public class LeftRightHandTests
    {
        PinchInputState _input;
        PinchSceneController _ctrl;

        [SetUp]
        public void SetUp()
        {
            _input = new GameObject("PinchInputState").AddComponent<PinchInputState>();
            var ctrlGo = new GameObject("PinchSceneController");
            _ctrl = ctrlGo.AddComponent<PinchSceneController>();

            // wire m_Input the way Start() does (Start also runs coroutines - not EditMode-safe)
            var field = typeof(PinchSceneController).GetField("m_Input",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            field.SetValue(_ctrl, _input);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_input.gameObject);
            Object.DestroyImmediate(_ctrl.gameObject);
        }

        static object Invoke(object obj, string method, params object[] args)
        {
            var m = obj.GetType().GetMethod(method,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.IsNotNull(m, method + " should exist");
            return m.Invoke(obj, args);
        }

        static void Feed(PinchInputModel model, float distance, bool tracked, Vector3 pos,
            PinchInputModel.GestureHint hint, int frames)
        {
            for (int i = 0; i < frames; i++)
                model.Update(distance, tracked, pos, 1f / 30f, hint);
        }

        [Test]
        public void FsmHand_IsTheRightModel()
        {
            // the contract the controller binds to - if this ever flips, every left/right
            // guarantee below silently inverts
            Assert.AreSame(_input.Right, _input.FsmHand);
        }

        [Test]
        public void LeftHandPinch_DoesNotMoveTheFsm()
        {
            // feed a full pinch cycle into the LEFT model only
            Feed(_input.Left, 0.015f, true, new Vector3(-0.3f, 1.3f, -1.8f),
                 PinchInputModel.GestureHint.None, 10);
            Assert.IsTrue(_input.Left.Pinched, "left pinch should engage the LEFT model");

            Invoke(_ctrl, "OnModelPinchEnter");
            Assert.AreEqual(PinchSceneController.PinchPhase.ShowPhoto, _ctrl.Phase,
                "left-hand pinch must not move the FSM");

            // left release must not trigger Reveal either
            Feed(_input.Left, 0.12f, true, new Vector3(-0.3f, 1.3f, -1.8f),
                 PinchInputModel.GestureHint.OpenPinch, 10);
            Invoke(_ctrl, "OnModelPinchExit", new object[] { Vector3.zero });
            Assert.AreEqual(PinchSceneController.PinchPhase.ShowPhoto, _ctrl.Phase,
                "left-hand release must not move the FSM");
        }

        [Test]
        public void RightHandPinch_MovesTheFsm()
        {
            Feed(_input.Right, 0.015f, true, new Vector3(0.3f, 1.3f, -1.8f),
                 PinchInputModel.GestureHint.None, 10);
            Assert.IsTrue(_input.Right.Pinched);
            Invoke(_ctrl, "OnModelPinchEnter");
            Assert.AreEqual(PinchSceneController.PinchPhase.Gather, _ctrl.Phase,
                "right-hand pinch drives Gather");

            Feed(_input.Right, 0.12f, true, new Vector3(0.3f, 1.3f, -1.8f),
                 PinchInputModel.GestureHint.OpenPinch, 10);
            Invoke(_ctrl, "OnModelPinchExit", new object[] { _input.Right.Velocity });
            Assert.AreEqual(PinchSceneController.PinchPhase.Reveal, _ctrl.Phase,
                "right-hand release drives Reveal");
        }

        [TestCase(0.08f)]
        [TestCase(2f)]
        public void TrackingInterruptedRelease_CancelsGather(float lossSeconds)
        {
            var hand = _input.Right;
            var position = new Vector3(0.3f, 1.3f, -1.8f);
            hand.Enter += () => Invoke(_ctrl, "OnModelPinchEnter");
            hand.Exit += velocity => Invoke(_ctrl, "OnModelPinchExit", velocity);
            hand.Update(0.015f, true, position, 0.1f);
            Assert.AreEqual(PinchSceneController.PinchPhase.Gather, _ctrl.Phase);
            hand.Update(0f, false, position, lossSeconds);
            hand.Update(0.12f, true, position, 0.1f);
            Assert.AreEqual(PinchSceneController.PinchPhase.ShowPhoto, _ctrl.Phase);
            hand.Update(0.015f, true, position, 0.1f);
            hand.Update(0.12f, true, position, 0.1f);
            Assert.AreEqual(PinchSceneController.PinchPhase.Reveal, _ctrl.Phase);
        }

        [Test]
        public void LeftHandPalm_DoesNotSetRightHandPauseKey()
        {
            // pause entry keys off CurrentRightHint == Palm; left palm hints must never
            // leak into the right-hand signal
            Assert.AreEqual(PinchInputModel.GestureHint.None, _input.CurrentRightHint);
            Feed(_input.Left, 0.12f, true, Vector3.zero, PinchInputModel.GestureHint.Palm, 5);
            Assert.AreEqual(PinchInputModel.GestureHint.None, _input.CurrentRightHint,
                "left palm must not set the right-hand pause key");
        }

        [Test]
        public void LeftAndRight_CanBePinchedIndependently()
        {
            Feed(_input.Left, 0.015f, true, Vector3.zero, PinchInputModel.GestureHint.None, 10);
            Feed(_input.Right, 0.015f, true, Vector3.zero, PinchInputModel.GestureHint.None, 10);
            Assert.IsTrue(_input.Left.Pinched);
            Assert.IsTrue(_input.Right.Pinched, "both hands can be pinched at once");

            // right releases, left keeps its pinch - FSM follows right only
            Feed(_input.Right, 0.12f, true, Vector3.zero, PinchInputModel.GestureHint.OpenPinch, 10);
            Assert.IsFalse(_input.Right.Pinched);
            Assert.IsTrue(_input.Left.Pinched, "left pinch unaffected by right release");
        }
    }
}
