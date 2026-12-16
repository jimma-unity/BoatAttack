#if UNITY_EDITOR
using UnityEditor;
using System.Linq;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
#endif
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Unity.Cinemachine;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;
using Object = UnityEngine.Object;

// lastQualityLevel tracks the quality level across play sessions for the editor-side poll in UtilityScheduler.
// It is meant to persist, and resetting it would only re-fire QualityLevelChange. QualityLevels never changes.
[NoAutoStaticsCleanup]
public static class Utility
{
    public static event Action<int, int> QualityLevelChange;
    private static int lastQualityLevel = -1;

    public static void CheckQualityLevel()
    {
        var curLevel = QualitySettings.GetQualityLevel();
        if (lastQualityLevel == curLevel) return;

        if(Debug.isDebugBuild)
            Debug.Log($"Quality level changed:{lastQualityLevel} to {curLevel}");
        var realIndex = GetTrueQualityLevel(curLevel);
        QualityLevelChange?.Invoke(curLevel, realIndex);
        lastQualityLevel = curLevel;
    }

    public static int GetTrueQualityLevel(int level)
    {
        return QualityLevels.IndexOf(QualitySettings.names[level]);
    }

    public static string RemoveWhitespace(string input)
    {
        return Regex.Replace(input, @"\s+", "");
    }

    public static void SafeDestroyChildren(Transform obj)
    {
        foreach (Transform child in obj)
        {
            SafeDestroy(child.gameObject);
        }
    }

    public static void ParentAndFillRectTransform(Transform child, Transform parent)
    {
        var tableTrans = child.transform as RectTransform;
        tableTrans.SetParent(parent, false);
        tableTrans.anchorMin = Vector2.zero;
        tableTrans.anchorMax = Vector2.one;
        tableTrans.offsetMin = tableTrans.offsetMax = Vector2.zero;
    }

    public static void SafeDestroy(Object obj)
    {
        if (obj != null)
        {
#if UNITY_EDITOR
            EditorApplication.delayCall += () => Object.DestroyImmediate(obj);
            return;
#else
            Object.Destroy(obj);
            return;
#endif
        }
    }

    private static readonly List<string> QualityLevels = new List<string> {"Low", "Medium", "High"};


#if UNITY_EDITOR
    public static string GetURPPackageVersion()
    {
        List<PackageInfo> packageJsons = AssetDatabase.FindAssets("package")
            .Select(AssetDatabase.GUIDToAssetPath).Where(x => AssetDatabase.LoadAssetAtPath<TextAsset>(x) != null)
            .Select(PackageInfo.FindForAssetPath).ToList();
            
        var URPInfo = packageJsons.Find(x => x.name == "com.unity.render-pipelines.universal");
        
        return URPInfo?.version;
    }
#endif

}

#if UNITY_EDITOR
[InitializeOnLoad]
internal class UtilityScheduler
{
    static UtilityScheduler()
    {
        // setup the things
        if(Debug.isDebugBuild)
            Debug.Log("Setting up some utilities");
        EditorApplication.update += Utility.CheckQualityLevel;
    }
}
#endif