using System;
using System.IO;
using UnityEngine;

namespace PinchDrop
{
    /// <summary>
    /// M7 (§10 收束段): memory records - when a collapse completes with nodes collected,
    /// one JSON line is appended to a persistent record file so the experience leaves a
    /// saveable trace (unlock/next-memory bookkeeping can build on this later).
    /// Desktop/batch: Application.persistentDataPath; the file is plain JSON-lines and
    /// never blocks the frame (fire-and-forget append with try/catch).
    /// </summary>
    public static class MemoryCollection
    {
        public const string FileName = "memories.jsonl";

        [Serializable]
        public class Record
        {
            public string memory;     // scene/memory id, e.g. "waterfall"
            public int nodes;         // nodes collected this run
            public int totalNodes;    // nodes available
            public string time;       // UTC timestamp
        }

        public static string FilePath =>
            Path.Combine(Application.persistentDataPath, FileName);

        /// <summary>Append one record. Returns the file path, or null on failure.</summary>
        public static string SaveRecord(string memory, int nodes, int totalNodes)
        {
            var rec = new Record
            {
                memory = memory,
                nodes = nodes,
                totalNodes = totalNodes,
                time = DateTime.UtcNow.ToString("o")
            };
            var line = JsonUtility.ToJson(rec);
            try
            {
                File.AppendAllText(FilePath, line + Environment.NewLine);
                Debug.Log($"[MemoryCollection] saved: {line}");
                return FilePath;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MemoryCollection] save failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Read all records (for future unlock/next-memory logic). Empty on error.</summary>
        public static System.Collections.Generic.List<Record> LoadAll()
        {
            var list = new System.Collections.Generic.List<Record>();
            try
            {
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    list.Add(JsonUtility.FromJson<Record>(line));
                }
            }
            catch { /* no file yet */ }
            return list;
        }
    }
}
