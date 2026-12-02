using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 memory node: a small pulsing shard placed inside the revealed gaussian scene.
    /// Activation is PROXIMITY-BASED against the interaction anchor (the tracked hand position
    /// on device, the pinch anchor in captures) - it is explicitly NOT real point-cloud
    /// collision; the gaussian data has no collision geometry, so the node uses a hand-sized
    /// activation volume, which is a proxy interaction by design.
    /// Visuals: a billboarded soft-dot quad (reuses GatherSoftDot) with a slow pulse. An
    /// activated node dims and stills; the node itself holds no audio (the controller plays it).
    /// </summary>
    public class MemoryNode : MonoBehaviour
    {
        [Tooltip("激活体积半径（米，交互代理体）")]
        public float activationRadius = 0.35f;
        [Tooltip("节点主题色（不同节点可不同）")]
        public Color nodeColor = new Color(0.55f, 0.8f, 1f, 1f);
        [Tooltip("脉冲周期（秒）")]
        public float pulsePeriod = 2.2f;

        public bool Activated { get; private set; }

        Vector3 m_BaseScale;
        Material m_Mat;
        float m_PulseT;
        float m_FlashT;
        static readonly int ColorProp = Shader.PropertyToID("_Color");

        void Start()
        {
            m_BaseScale = transform.localScale;
            var rnd = GetComponent<Renderer>();
            if (rnd != null) m_Mat = rnd.material;
        }

        /// <summary>
        /// Called by the controller every frame while the space is revealed.
        /// Returns true on the frame this node activates.
        /// </summary>
        public bool Tick(Vector3 anchor, float dt)
        {
            if (Activated)
            {
                m_FlashT += dt;
                // settled state: small, still, softly present
                float settle = Mathf.Clamp01(m_FlashT / 0.6f);
                transform.localScale = Vector3.Lerp(m_BaseScale, m_BaseScale * 0.5f, settle);
                if (m_Mat != null)
                    m_Mat.SetColor(ColorProp, Color.Lerp(nodeColor * 2.2f, nodeColor * 0.8f, settle));
                return false;
            }

            m_PulseT += dt;
            float pulse = 0.5f + 0.5f * Mathf.Sin(m_PulseT * Mathf.PI * 2f / Mathf.Max(pulsePeriod, 0.1f));
            transform.localScale = m_BaseScale * (1f + 0.25f * pulse);
            if (m_Mat != null)
            {
                var c = nodeColor * (1.2f + 0.9f * pulse);
                c.a = 1f;
                m_Mat.SetColor(ColorProp, c);
            }

            if (Vector3.SqrMagnitude(anchor - transform.position) <= activationRadius * activationRadius)
            {
                Activated = true;
                m_FlashT = 0f;
                return true;
            }
            return false;
        }

        /// <summary>Reset for replay (used by the scene reset path).</summary>
        public void ResetNode()
        {
            Activated = false;
            m_PulseT = 0f;
            m_FlashT = 0f;
            transform.localScale = m_BaseScale;
        }
    }
}
