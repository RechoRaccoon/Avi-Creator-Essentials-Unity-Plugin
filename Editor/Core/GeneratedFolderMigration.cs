using UnityEditor;

namespace AviCreatorEssentials
{
    /// <summary>
    /// Older versions saved the Ear Shaper's meshes in Assets/AviCreatorEssentials/Generated, a folder the package manager
    /// cleans out on every update. This moves anything still there into Assets/Avi Creator Essentials Data/Generated once.
    /// Moving keeps every asset's GUID, so the avatar keeps pointing at the same meshes and the shapers can still resume.
    /// </summary>
    [InitializeOnLoad]
    static class GeneratedFolderMigration
    {
        const string OldFolder = "Assets/AviCreatorEssentials/Generated";

        static GeneratedFolderMigration()
        {
            EditorApplication.delayCall += Migrate;
        }

        static void EnsureFolder(string path)
        {
            var parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        static void Migrate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !AssetDatabase.IsValidFolder(OldFolder)) return;
            string newRoot = APUtil.DataRoot + "/Generated";
            EnsureFolder(newRoot);
            int moved = 0;
            foreach (string sub in AssetDatabase.GetSubFolders(OldFolder))
            {
                string name = sub.Substring(sub.LastIndexOf('/') + 1);
                string dest = newRoot + "/" + name;
                if (!AssetDatabase.IsValidFolder(dest))
                {
                    if (string.IsNullOrEmpty(AssetDatabase.MoveAsset(sub, dest))) moved++;
                    continue;
                }
                foreach (string guid in AssetDatabase.FindAssets("", new[] { sub }))
                {
                    string p = AssetDatabase.GUIDToAssetPath(guid);
                    if (AssetDatabase.IsValidFolder(p) || System.IO.Path.GetDirectoryName(p).Replace('\\', '/') != sub) continue;
                    string to = AssetDatabase.GenerateUniqueAssetPath(dest + "/" + System.IO.Path.GetFileName(p));
                    if (string.IsNullOrEmpty(AssetDatabase.MoveAsset(p, to))) moved++;
                }
            }
            if (AssetDatabase.FindAssets("", new[] { OldFolder }).Length == 0) AssetDatabase.DeleteAsset(OldFolder);
            AssetDatabase.SaveAssets();
            if (moved > 0) UnityEngine.Debug.Log("[Avi Creator Essentials] Moved your generated meshes to " + newRoot + " so package updates can't delete them.");
        }
    }
}
