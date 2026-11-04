using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// The editor's side of `dev.sh look`: an environment's views rendered with the Quest's quality level (its URP asset:
/// Forward, MSAA 4x, no HDR), at the headset's sharpness and again supersampled 3x. Where the two differ is what
/// shimmers as the head moves, which a still capture otherwise hides. Called through `unity command eval_file`.
public static class ZrLookCapture
{
    public static string Capture(string scenePath, string viewsFile, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var views = ZrLook.Parse(File.ReadAllLines(viewsFile));
        Scene scene = SceneManager.GetSceneByPath(scenePath);
        bool opened = !scene.isLoaded;
        if (opened)
            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
        Scene active = SceneManager.GetActiveScene();
        int quality = QualitySettings.GetQualityLevel();
        // The level Android starts with, so the editor renders through the Quest's URP asset rather than the PC one.
        int android = AndroidQualityLevel();
        string done = "";
        try
        {
            SceneManager.SetActiveScene(scene);
            QualitySettings.SetQualityLevel(android, true);
            foreach (var v in views)
            {
                if (v.Head)
                    continue;
                byte[] native = ZrLook.Render(v, 1), supersampled = ZrLook.Render(v, 3);
                if (native == null || supersampled == null)
                    continue;
                File.WriteAllBytes(Path.Combine(outDir, v.Name + ".png"), native);
                File.WriteAllBytes(Path.Combine(outDir, v.Name + "@3x.png"), supersampled);
                done += v.Name + " ";
            }
        }
        finally
        {
            QualitySettings.SetQualityLevel(quality, true);
            if (active.IsValid() && active != scene)
                SceneManager.SetActiveScene(active);
            if (opened)
                EditorSceneManager.CloseScene(scene, true);
        }
        return $"{done.Trim()} ({QualitySettings.names[android]} quality) into {outDir}";
    }

    static int AndroidQualityLevel()
    {
        var so = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")[0]);
        var defaults = so.FindProperty("m_PerPlatformDefaultQuality");
        for (int i = 0; i < defaults.arraySize; i++)
        {
            var entry = defaults.GetArrayElementAtIndex(i);
            if (entry.FindPropertyRelative("first").stringValue == "Android")
                return entry.FindPropertyRelative("second").intValue;
        }
        return QualitySettings.GetQualityLevel();
    }
}
