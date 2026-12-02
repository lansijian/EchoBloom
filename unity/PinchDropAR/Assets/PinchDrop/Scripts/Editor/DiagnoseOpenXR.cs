using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace PinchDrop.EditorTools
{
    /// <summary>
    /// 一次性诊断：dump OpenXR 各构建目标组的特性清单与 Editor 构建目标状态。
    /// 用法：Unity -batchmode -quit -executeMethod PinchDrop.EditorTools.DiagnoseOpenXR.Dump
    /// </summary>
    public static class DiagnoseOpenXR
    {
        public static void Dump()
        {
            Debug.Log("[Diag] activeBuildTarget=" + EditorUserBuildSettings.activeBuildTarget
                      + " selectedBuildTargetGroup=" + EditorUserBuildSettings.selectedBuildTargetGroup);

            var groups = new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android };
            foreach (var group in groups)
            {
                var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
                if (settings == null)
                {
                    Debug.Log("[Diag] " + group + ": settings == null");
                    continue;
                }

                var all = settings.GetFeatures().ToList();
                var interaction = settings.GetFeatures<OpenXRInteractionFeature>().ToList();
                int enabledInteraction = 0;
                foreach (var f in interaction) if (f != null && f.enabled) enabledInteraction++;

                Debug.Log("[Diag] " + group + ": allFeatures=" + all.Count
                          + " interactionFeatures=" + interaction.Count
                          + " enabledInteraction=" + enabledInteraction
                          + " asset=" + AssetDatabase.GetAssetPath(settings));

                foreach (var f in all)
                {
                    if (f == null) { Debug.Log("[Diag]   " + group + ": <null feature>"); continue; }
                    var t = f.GetType();
                    Debug.Log("[Diag]   " + group + ": " + t.Name + " enabled=" + f.enabled
                              + " isInteraction=" + typeof(OpenXRInteractionFeature).IsAssignableFrom(t));
                }
            }

            var perTarget = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
            Debug.Log("[Diag] Android XRGeneralSettings null? " + (perTarget == null));
            if (perTarget != null && perTarget.Manager != null)
            {
                var names = new List<string>();
                foreach (var l in perTarget.Manager.loaders) names.Add(l == null ? "<null>" : l.GetType().Name);
                Debug.Log("[Diag] Android loaders: " + string.Join(", ", names.ToArray()));
            }
        }
    }
}
