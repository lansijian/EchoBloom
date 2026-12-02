using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PinchDrop.EditorTools
{
    // R277: inspect what the Main scene actually contains and where it sits relative
    // to the camera. Written because the pixel probe returned four identical frames and
    // a low pixel count cannot, by itself, distinguish "nothing is in front of the camera"
    // from "everything is in front but fails to rasterise".
    public static class SceneInspect
    {
        public static void Run()
        {
            var proj = Directory.GetParent(Application.dataPath).FullName;
            var rp = Path.Combine(proj, "scene_inspect_result.txt");
            var L = new List<string>();

            EditorSceneManager.OpenScene("Assets/PinchDrop/Scenes/Main.unity", OpenSceneMode.Single);
            var cam = Camera.main;
            L.Add("camera=" + (cam != null ? cam.name : "null"));
            if (cam != null)
            {
                L.Add("  pos=" + cam.transform.position.ToString("F3") + " rot=" + cam.transform.eulerAngles.ToString("F2")
                      + " near=" + cam.nearClipPlane + " far=" + cam.farClipPlane + " fov=" + cam.fieldOfView);
            }

            var roots = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects();
            L.Add("rootObjects=" + roots.Length);
            foreach (var go in roots)
            {
                var all = go.GetComponentsInChildren<Transform>(true);
                foreach (var t in all)
                {
                    var g = t.gameObject;
                    var rends = g.GetComponents<Renderer>();
                    var mfs = g.GetComponents<MeshFilter>();
                    string rinfo = "";
                    foreach (var r in rends)
                    {
                        rinfo += " " + r.GetType().Name + "(enabled=" + r.enabled + ",mat="
                                 + (r.sharedMaterial != null ? r.sharedMaterial.name : "null")
                                 + ",bounds=" + r.bounds.size.ToString("F2") + ")";
                    }
                    string minfo = "";
                    foreach (var mf in mfs) minfo += " mesh=" + (mf.sharedMesh != null ? mf.sharedMesh.name : "null");

                    string vis = "";
                    if (cam != null)
                    {
                        var vp = cam.WorldToViewportPoint(t.position);
                        vis = " viewport=" + vp.ToString("F2");
                    }

                    L.Add("  " + g.name + " active=" + g.activeInHierarchy
                          + " pos=" + t.position.ToString("F3")
                          + " scale=" + t.lossyScale.ToString("F3")
                          + rinfo + minfo + vis);
                }
            }

            File.WriteAllLines(rp, L);
            foreach (var l in L) Debug.Log("[SceneInspect] " + l);
            EditorApplication.Exit(0);
        }
    }
}
