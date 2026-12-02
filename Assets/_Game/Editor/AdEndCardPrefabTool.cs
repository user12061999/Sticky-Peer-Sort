using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace StickyPeerSort.EditorTools
{
    // Bakes the code-built ad end card into an editable prefab: Assets/_Game/Ads/Prefabs/AdEndCard.prefab.
    // Art / sound settings come from an AdEndCard left on the open scene's rig (older Ad_V1 scenes have one) or the defaults;
    // the UI theme comes from the scene's GameplayUI. Text materials (outline / underlay) are saved next to the prefab.
    // The rig in the open scene gets the prefab assigned; other scenes find it by its default path.
    static class AdEndCardPrefabTool
    {
        const string Menu = "Tools/Sticker Category Game/Ads/";
        const string ThemeFallback = "Assets/_Game/UI/LayerLabTheme.asset";

        [MenuItem(Menu + "Create End Card Prefab")]
        static void Create()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("End card prefab", "Exit Play mode first.", "OK"); return; }
            var path = AdEndCard.PrefabPath;
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null &&
                !EditorUtility.DisplayDialog("End card prefab", path + " already exists.\nOverwrite it with a freshly built card? Your edits to it will be lost.", "Overwrite", "Cancel"))
                return;

            var folder = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(folder);
            var ui = Object.FindAnyObjectByType<GameplayUI>();
            var theme = ui != null && ui.theme != null ? ui.theme : AssetDatabase.LoadAssetAtPath<GameplayUITheme>(ThemeFallback);
            var rig = Object.FindAnyObjectByType<AdCaptureRig>();
            var settings = rig != null ? rig.GetComponent<AdEndCard>() : null;   // leftover component from the first Ad_V1 scene

            var root = new GameObject("AdEndCard", typeof(RectTransform));
            try
            {
                var rect = (RectTransform)root.transform; rect.sizeDelta = new Vector2(1080, 1350);   // 4:5 frame in canvas units, for editing
                var card = root.AddComponent<AdEndCard>();
                if (settings != null) EditorUtility.CopySerialized(settings, card);
                card.group = null; card.icon = card.logo = card.button = card.shine = null;
                if (card.buttonSound == null) card.buttonSound = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Game/Audio/button.wav");
                card.BuildContents(theme);

                // TMP materials made in code are scene objects; save them so the prefab keeps its outlines
                foreach (var text in root.GetComponentsInChildren<TMP_Text>(true))
                {
                    var material = text.fontSharedMaterial;
                    if (material == null || AssetDatabase.Contains(material)) continue;
                    var materialPath = folder + "/" + material.name + ".mat";
                    var existing = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                    if (existing != null) { EditorUtility.CopySerialized(material, existing); text.fontSharedMaterial = existing; }
                    else { AssetDatabase.CreateAsset(material, materialPath); text.fontSharedMaterial = material; }
                }

                var prefab = PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved);
                if (!saved || prefab == null) { Debug.LogError("[AdEndCard] Could not save " + path); return; }
                AssetDatabase.SaveAssets();

                if (rig != null)
                {
                    Undo.RecordObject(rig, "Assign end card prefab");
                    rig.endCardPrefab = prefab.GetComponent<AdEndCard>();
                    if (settings != null) Undo.DestroyObjectImmediate(settings);   // the rig no longer carries a card of its own
                    EditorSceneManager.MarkSceneDirty(rig.gameObject.scene);
                }
                Selection.activeObject = prefab; EditorGUIUtility.PingObject(prefab);
                Debug.Log("[AdEndCard] Saved " + path + (rig != null ? " and assigned it to the rig (save the scene)." : ".") +
                          " Double-click it to edit. Keep Icon / Logo / Button sized with width & height, not scale (the animation drives scale).");
            }
            finally { Object.DestroyImmediate(root); }
        }

        // Copies the game's own "COLLECTION COMPLETE!" popup, exactly as skinned at runtime, into an editable ad prefab.
        // Needs Play mode (the popup is skinned by code when it opens); the popup is opened briefly and closed again.
        [MenuItem(Menu + "Create Level Clear Prefab")]
        static void CreateLevelClear()
        {
            if (!EditorApplication.isPlaying) { EditorUtility.DisplayDialog("Level clear prefab", "Enter Play mode in the ad scene first (the popup is skinned when the game opens it), then run this again.", "OK"); return; }
            var ui = Object.FindAnyObjectByType<GameplayUI>();
            if (ui == null || ui.modal == null) { EditorUtility.DisplayDialog("Level clear prefab", "No GameplayUI popup found in the open scene.", "OK"); return; }
            var path = AdLevelClear.PrefabPath;
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null &&
                !EditorUtility.DisplayDialog("Level clear prefab", path + " already exists.\nOverwrite it with a fresh copy of the game popup? Your edits to it will be lost.", "Overwrite", "Cancel"))
                return;
            EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'));

            bool wasOpen = ui.modal.activeSelf;
            string body = ui.modalBody != null && wasOpen ? ui.modalBody.text : "";
            if (!wasOpen || ui.modalTitle == null || !ui.modalTitle.text.Contains("COMPLETE"))
                ui.ShowModal("COLLECTION COMPLETE!", "+45 coins. Album updated.", "NEXT LEVEL", () => { }, "RETRY", () => { });
            else if (!string.IsNullOrEmpty(body)) ui.modalBody.text = body;
            ui.modal.SetActive(true);

            var copy = Object.Instantiate(ui.modal);
            try
            {
                copy.name = "AdLevelClear"; copy.SetActive(true);
                var rect = (RectTransform)copy.transform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
                rect.sizeDelta = new Vector2(1080, 1350); rect.anchoredPosition = Vector2.zero; rect.localScale = Vector3.one;   // 4:5 frame, canvas units
                // runtime-only helpers (button sounds bound to the live game) and parts the win popup never shows
                foreach (var helper in copy.GetComponentsInChildren<UIButtonSound>(true)) Object.DestroyImmediate(helper);
                foreach (var name in new[] { "Sound toggle", "Scrapbook full tray" })
                    foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                        if (t != null && t.name == name) { Object.DestroyImmediate(t.gameObject); break; }
                foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                    if (t != null && !t.gameObject.activeSelf && t.name != "Shine") Object.DestroyImmediate(t.gameObject);   // hidden leftovers
                var card = copy.AddComponent<AdLevelClear>();
                if (!copy.TryGetComponent(out card.group)) card.group = copy.AddComponent<CanvasGroup>();
                card.panel = FindChild(copy.transform, ui.modalTitle != null && ui.modalTitle.transform.parent != null ? ui.modalTitle.transform.parent.name : "Modal frame") as RectTransform;
                var prefab = PrefabUtility.SaveAsPrefabAsset(copy, path, out bool saved);
                if (!saved || prefab == null) { Debug.LogError("[AdLevelClear] Could not save " + path); return; }
                AssetDatabase.SaveAssets();
                Selection.activeObject = prefab; EditorGUIUtility.PingObject(prefab);
                Debug.Log("[AdLevelClear] Saved " + path + ". The ad scene uses it automatically. Edit it outside Play mode; keep the panel sized with width & height, not scale (the pop animation drives scale).");
            }
            finally
            {
                Object.DestroyImmediate(copy);
                if (!wasOpen) ui.HideModal();
            }
        }

        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
