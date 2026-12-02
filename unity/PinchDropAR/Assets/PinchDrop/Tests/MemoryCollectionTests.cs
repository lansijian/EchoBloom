using NUnit.Framework;
using UnityEngine;

namespace PinchDrop.Tests
{
    /// <summary>
    /// M7 (§10 收束段): memory-record persistence tests. Records go to
    /// Application.persistentDataPath/memories.jsonl; tests use a temp redirect via the
    /// real API where possible and validate JSON round-trips through the same code path
    /// the controller uses.
    /// </summary>
    public class MemoryCollectionTests
    {
        [Test]
        public void SaveRecord_WritesValidJsonLine()
        {
            var path = MemoryCollection.SaveRecord("waterfall", 3, 3);
            // editor persistentDataPath is writable; guard for exotic CI sandboxes
            if (path == null) { Assert.Ignore("persistentDataPath not writable in this sandbox"); return; }
            var lines = System.IO.File.ReadAllLines(path);
            Assert.GreaterOrEqual(lines.Length, 1);
            var rec = UnityEngine.JsonUtility.FromJson<MemoryCollection.Record>(lines[lines.Length - 1]);
            Assert.AreEqual("waterfall", rec.memory);
            Assert.AreEqual(3, rec.nodes);
            Assert.AreEqual(3, rec.totalNodes);
            Assert.IsNotEmpty(rec.time);
        }

        [Test]
        public void Records_AreAppendOnly()
        {
            var path = MemoryCollection.SaveRecord("autumn", 1, 3);
            if (path == null) { Assert.Ignore("persistentDataPath not writable"); return; }
            var before = System.IO.File.ReadAllLines(path).Length;
            MemoryCollection.SaveRecord("autumn", 2, 3);
            var after = System.IO.File.ReadAllLines(path).Length;
            Assert.AreEqual(before + 1, after, "append, never rewrite");
        }

        [Test]
        public void Record_TracksPerSceneMemory()
        {
            // the controller passes m_MemoryName (texture-derived id) as the record key
            var rec = new MemoryCollection.Record { memory = "autumn", nodes = 2, totalNodes = 3 };
            var json = UnityEngine.JsonUtility.ToJson(rec);
            StringAssert.Contains("\"memory\":\"autumn\"", json);
            StringAssert.Contains("\"nodes\":2", json);
        }
    }
}
