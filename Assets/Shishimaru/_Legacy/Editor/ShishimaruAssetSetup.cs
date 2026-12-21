using System;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// 獅子丸の VisualRoot を構築する Editor 専用メニュー。
/// FBX 内部 fileID は扱わず、FBX と AnimationClip を AssetDatabase API から取得する。
/// </summary>
public static class ShishimaruAssetSetup
{
    const string Root = "Assets/Shishimaru";
    // 切り出し版リポジトリのフォルダ構成に合わせてパスを変更
    const string ModelDirectory = Root + "/AnimationSources";   // 旧方式のアニメ別 FBX
    const string PrefabPath = Root + "/Prefabs/Shishimaru.prefab";
    const string ControllerDirectory = Root + "/_Legacy/GeneratedControllers";
    const string MaterialDirectory = ModelDirectory + "/Materials";

    static readonly VisualDefinition[] Visuals =
    {
        new VisualDefinition("Idle", "shishimaru_anim_idle.fbx", "Idle_A", true),
        new VisualDefinition("Walk", "shishimaru_anim_walk.fbx", "Walk", true),
        new VisualDefinition("Eat01", "shishimaru_anim_eat01.fbx", "Eat01", false),
        new VisualDefinition("Eat02", "shishimaru_anim_eat02.fbx", "Eat02", false),
        new VisualDefinition("Greeting", "shishimaru_anim_greeting.fbx", "Greeting", false),
    };

    [MenuItem("Tools/WishTree/Configure Shishimaru VisualRoot")]
    static void ConfigureVisualRoot()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[Shishimaru] Play Mode 中は変更しません。停止後に Tools/WishTree/Configure Shishimaru VisualRoot を実行してください。");
            return;
        }

        if (!AssetDatabase.IsOpenForEdit(PrefabPath, StatusQueryOptions.UseCachedIfPossible))
        {
            Debug.LogWarning("[Shishimaru] Prefab が Editor/Version Control で lock 中です。lock を解除後、Tools/WishTree/Configure Shishimaru VisualRoot を実行してください。");
            return;
        }

        var prefabRoot = PrefabUtility.LoadPrefabContents(PrefabPath);
        if (prefabRoot == null)
        {
            Debug.LogError($"[Shishimaru] Prefab を開けません: {PrefabPath}");
            return;
        }

        try
        {
            var visualRoot = FindOrCreateChild(prefabRoot.transform, "VisualRoot");
            var models = new GameObject[Visuals.Length];
            for (int i = 0; i < Visuals.Length; i++)
                models[i] = ConfigureVisual(visualRoot, Visuals[i]);

            var controller = prefabRoot.GetComponent<ShishimaruVisualController>();
            if (controller == null)
                controller = prefabRoot.AddComponent<ShishimaruVisualController>();
            controller.Configure(models[0], models[1], models[2], models[3], models[4]);

            // 親は移動・給餌・VisualController を持つだけ。旧方式のように制御コンポーネントを
            // FBX 子へ移動しないため、既存の親 Transform と serialized 設定を保持できる。
            PrefabUtility.SaveAsPrefabAsset(prefabRoot, PrefabPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[Shishimaru] VisualRoot を構築しました。Scene 上の Prefab instance は通常の Prefab 更新として反映されます。");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(prefabRoot);
        }
    }

    const string SingleModelFbxName = "shishimaru_model.fbx";
    const string RootControllerPath = Root + "/Animations/Shishimaru.controller";
    const string SingleModelDirectory = Root + "/Models";

    /// <summary>
    /// VisualRoot 配下の5モデル切替方式（アニメーション間の切り替わりが瞬間的で目立つ）をやめ、
    /// shishimaru_model.fbx 1体 + Shishimaru.controller（Eat01→Eat02→Greeting を
    /// Has Exit Time で自動遷移させる、クロスフェード付きの単一 AnimatorController）に一本化する。
    /// VisualRoot はこのメニューで完全に削除する。元の方式に戻したい場合は
    /// 「Configure Shishimaru VisualRoot」を再実行すれば VisualRoot ごと作り直せる
    /// （Git 管理下なら prefab のコミット履歴からも復元できる）。
    /// </summary>
    [MenuItem("Tools/WishTree/Configure Shishimaru Single Model (Experimental)")]
    static void ConfigureSingleModel()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[Shishimaru] Play Mode 中は変更しません。停止後に Tools/WishTree/Configure Shishimaru Single Model を実行してください。");
            return;
        }

        if (!AssetDatabase.IsOpenForEdit(PrefabPath, StatusQueryOptions.UseCachedIfPossible))
        {
            Debug.LogWarning("[Shishimaru] Prefab が Editor/Version Control で lock 中です。lock を解除後に実行してください。");
            return;
        }

        string fbxPath = SingleModelDirectory + "/" + SingleModelFbxName;
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        if (source == null)
        {
            Debug.LogError($"[Shishimaru] {fbxPath} が見つかりません。");
            return;
        }

        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(RootControllerPath);
        if (controller == null)
        {
            Debug.LogError($"[Shishimaru] {RootControllerPath} が見つかりません。");
            return;
        }

        var prefabRoot = PrefabUtility.LoadPrefabContents(PrefabPath);
        if (prefabRoot == null)
        {
            Debug.LogError($"[Shishimaru] Prefab を開けません: {PrefabPath}");
            return;
        }

        try
        {
            // 旧方式（VisualRoot 配下の5モデル、FBX 切り替え）は完全に削除する。
            var oldVisualRoot = prefabRoot.transform.Find("VisualRoot");
            if (oldVisualRoot != null)
                UnityEngine.Object.DestroyImmediate(oldVisualRoot.gameObject);

            var existing = prefabRoot.transform.Find("Model");
            GameObject modelInstance;
            if (existing != null && PrefabUtility.GetCorrespondingObjectFromSource(existing.gameObject) == source)
            {
                modelInstance = existing.gameObject;
            }
            else
            {
                if (existing != null)
                    UnityEngine.Object.DestroyImmediate(existing.gameObject);
                modelInstance = PrefabUtility.InstantiatePrefab(source, prefabRoot.scene) as GameObject;
                modelInstance.name = "Model";
                modelInstance.transform.SetParent(prefabRoot.transform, false);
            }

            // Generic Avatar のボーンパスは shishimaru_model.fbx 自身のルートからの相対パスで
            // 記録されているため、Animator は Model（このインスタンス自身）に置く。
            // ルートに置くと "Model/…" という余計な階層が挟まり、ボーンが解決できず
            // アニメーションが再生されない（Tポーズのまま）状態になる。
            var modelAnimator = modelInstance.GetComponent<Animator>();
            if (modelAnimator == null)
                modelAnimator = modelInstance.AddComponent<Animator>();
            modelAnimator.runtimeAnimatorController = controller;
            modelAnimator.applyRootMotion = false;

            // ルート自身の Animator はメッシュを持たず、Has Exit Time の進行タイマー役も
            // Model 側の Animator に一本化するため不要。RequireComponent(Animator) は
            // AnimalWanderer/AnimalFeeder から外してあるので安全に削除できる。
            var rootAnimator = prefabRoot.GetComponent<Animator>();
            if (rootAnimator != null)
                UnityEngine.Object.DestroyImmediate(rootAnimator);

            // 旧方式専用の ShishimaruVisualController も不要（PlayBodyState 呼び出しは
            // AnimalFeeder/AnimalWanderer 側のフォールバックで Animator.CrossFadeInFixedTime に
            // 自動的に切り替わる）。
            var visualController = prefabRoot.GetComponent<ShishimaruVisualController>();
            if (visualController != null)
                UnityEngine.Object.DestroyImmediate(visualController);

            PrefabUtility.SaveAsPrefabAsset(prefabRoot, PrefabPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[Shishimaru] 単一モデル構成に切り替えました。Animator は Model 子オブジェクトへ移動し、ルートの Animator・ShishimaruVisualController・VisualRoot（配下の5モデルごと）は削除しました。" +
                      "Console に Avatar 関連の警告が出ないか確認してください。");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(prefabRoot);
        }
    }

    [MenuItem("Tools/WishTree/Generate Shishimaru External Unlit Materials")]
    static void GenerateExternalUnlitMaterials()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            Debug.LogWarning("[Shishimaru] Unity が編集可能な状態ではないため、材質の生成・remap は実行しません。");
            return;
        }

        var fbxPaths = FindShishimaruFbxPaths();
        foreach (string fbxPath in fbxPaths)
        {
            if (!AssetDatabase.IsOpenForEdit(fbxPath, StatusQueryOptions.UseCachedIfPossible))
            {
                Debug.LogWarning($"[Shishimaru] FBX が Editor/Version Control で lock 中です。変更しません: {fbxPath}");
                return;
            }
        }

        EnsureFolder(MaterialDirectory);
        var unlitShader = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlitShader == null)
        {
            Debug.LogError("[Shishimaru] Universal Render Pipeline/Unlit shader が見つかりません。");
            return;
        }

        int created = 0;
        int remapped = 0;
        int preserved = 0;
        foreach (string fbxPath in fbxPaths)
        {
            var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogWarning($"[Shishimaru] ModelImporter が見つかりません: {fbxPath}");
                continue;
            }

            var externalObjects = importer.GetExternalObjectMap();
            bool changed = false;
            foreach (var sourceMaterial in GetEmbeddedMaterials(fbxPath))
            {
                var identifier = new AssetImporter.SourceAssetIdentifier(typeof(Material), sourceMaterial.name);
                if (externalObjects.ContainsKey(identifier))
                {
                    // 既存の remap は、ユーザーが選んだ材質も含めて絶対に置き換えない。
                    preserved++;
                    continue;
                }

                string materialPath = MaterialDirectory + "/" + MaterialFileName(fbxPath, sourceMaterial.name) + ".mat";
                var externalMaterial = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if (externalMaterial == null)
                {
                    externalMaterial = CreateUnlitMaterial(sourceMaterial, unlitShader);
                    AssetDatabase.CreateAsset(externalMaterial, materialPath);
                    created++;
                }
                // 既存ファイルはユーザー調整済みとして扱い、変更しない。

                importer.AddRemap(identifier, externalMaterial);
                changed = true;
                remapped++;
            }

            if (changed)
            {
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
            }
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"[Shishimaru] 外部 Unlit 材質: {created} 件生成、{remapped} 件 remap、既存 {preserved} 件を保持しました。");
    }

    static GameObject ConfigureVisual(Transform visualRoot, VisualDefinition definition)
    {
        string fbxPath = ModelDirectory + "/" + definition.fbxFileName;
        ConfigureImporter(fbxPath, definition.loopTime);

        var source = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        var clip = FindAnimationClip(fbxPath);
        if (source == null || clip == null)
            throw new InvalidOperationException($"[Shishimaru] FBX または AnimationClip が見つかりません: {fbxPath}");

        var existing = visualRoot.Find(definition.objectName);
        GameObject instance;
        if (existing != null && PrefabUtility.GetCorrespondingObjectFromSource(existing.gameObject) == source)
        {
            instance = existing.gameObject;
        }
        else
        {
            if (existing != null)
                UnityEngine.Object.DestroyImmediate(existing.gameObject);
            instance = PrefabUtility.InstantiatePrefab(source, visualRoot.gameObject.scene) as GameObject;
            instance.name = definition.objectName;
            instance.transform.SetParent(visualRoot, false);
        }

        var animator = instance.GetComponent<Animator>();
        if (animator == null)
            animator = instance.AddComponent<Animator>();
        animator.runtimeAnimatorController = GetOrCreateController(definition, clip);
        animator.applyRootMotion = false;
        instance.SetActive(definition.objectName == "Idle");
        return instance;
    }

    static void ConfigureImporter(string fbxPath, bool loopTime)
    {
        var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        if (importer == null)
            throw new InvalidOperationException($"[Shishimaru] ModelImporter が見つかりません: {fbxPath}");

        // clipAnimations に既存のカスタム設定があれば必ずそれを編集する。
        // defaultClipAnimations を常に代入すると、ユーザーが調整した範囲やイベントを失う。
        var clips = importer.clipAnimations;
        if (clips == null || clips.Length == 0)
            clips = importer.defaultClipAnimations;
        bool changed = false;
        foreach (var clip in clips)
        {
            if (clip.loopTime != loopTime)
            {
                clip.loopTime = loopTime;
                changed = true;
            }
        }
        if (changed)
        {
            importer.clipAnimations = clips;
            importer.SaveAndReimport();
        }
    }

    static AnimationClip FindAnimationClip(string fbxPath)
    {
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
        {
            var clip = asset as AnimationClip;
            if (clip != null && !clip.name.StartsWith("__preview__", StringComparison.Ordinal))
                return clip;
        }
        return null;
    }

    static RuntimeAnimatorController GetOrCreateController(VisualDefinition definition, AnimationClip clip)
    {
        EnsureFolder(ControllerDirectory);
        string path = ControllerDirectory + "/Shishimaru_" + definition.objectName + ".controller";
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        if (controller == null)
            controller = AnimatorController.CreateAnimatorControllerAtPath(path);

        var layer = controller.layers[0];
        var stateMachine = layer.stateMachine;
        var states = stateMachine.states;
        AnimatorState state;
        if (states.Length == 0)
            state = stateMachine.AddState(definition.stateName);
        else
        {
            state = states[0].state;
            state.name = definition.stateName;
            for (int i = states.Length - 1; i > 0; i--)
                stateMachine.RemoveState(states[i].state);
        }
        state.motion = clip;
        stateMachine.defaultState = state;
        controller.layers = new[] { layer };
        EditorUtility.SetDirty(controller);
        return controller;
    }

    static Transform FindOrCreateChild(Transform parent, string name)
    {
        var child = parent.Find(name);
        if (child != null)
            return child;
        var root = new GameObject(name).transform;
        root.SetParent(parent, false);
        return root;
    }

    static string[] FindShishimaruFbxPaths()
    {
        var guids = AssetDatabase.FindAssets("t:Model", new[] { ModelDirectory, SingleModelDirectory });
        var paths = new System.Collections.Generic.List<string>();
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.Equals(System.IO.Path.GetExtension(path), ".fbx", StringComparison.OrdinalIgnoreCase))
                paths.Add(path);
        }
        return paths.ToArray();
    }

    static System.Collections.Generic.IEnumerable<Material> GetEmbeddedMaterials(string fbxPath)
    {
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
        {
            var material = asset as Material;
            if (material != null)
                yield return material;
        }
    }

    static string MaterialFileName(string fbxPath, string materialName)
    {
        string fbxName = System.IO.Path.GetFileNameWithoutExtension(fbxPath);
        return SanitizeFileName(fbxName) + "_" + SanitizeFileName(materialName);
    }

    static string SanitizeFileName(string value)
    {
        foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
            value = value.Replace(invalid, '_');
        return value.Replace('/', '_').Replace('\\', '_');
    }

    static Material CreateUnlitMaterial(Material source, Shader unlitShader)
    {
        var material = new Material(unlitShader) { name = source.name };
        Texture texture = source.mainTexture;
        Color color = source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor")
            : source.HasProperty("_Color") ? source.GetColor("_Color") : Color.white;

        if (material.HasProperty("_BaseMap"))
        {
            material.SetTexture("_BaseMap", texture);
            if (texture != null)
            {
                string sourceTextureProperty = source.HasProperty("_BaseMap") ? "_BaseMap" : "_MainTex";
                material.SetTextureScale("_BaseMap", source.GetTextureScale(sourceTextureProperty));
                material.SetTextureOffset("_BaseMap", source.GetTextureOffset(sourceTextureProperty));
            }
        }
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", color);
        return material;
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path))
            return;

        string parent = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
        string folderName = System.IO.Path.GetFileName(path);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(folderName))
            throw new ArgumentException($"Assets 配下のフォルダパスが必要です: {path}");

        EnsureFolder(parent);
        if (!AssetDatabase.IsValidFolder(path))
            AssetDatabase.CreateFolder(parent, folderName);
    }

    readonly struct VisualDefinition
    {
        public readonly string objectName;
        public readonly string fbxFileName;
        public readonly string stateName;
        public readonly bool loopTime;

        public VisualDefinition(string objectName, string fbxFileName, string stateName, bool loopTime)
        {
            this.objectName = objectName;
            this.fbxFileName = fbxFileName;
            this.stateName = stateName;
            this.loopTime = loopTime;
        }
    }
}
