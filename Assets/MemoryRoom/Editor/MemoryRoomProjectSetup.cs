using System;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

namespace MemoryRoom.Editor
{
    public static class MemoryRoomProjectSetup
    {
        private static readonly string[] RequiredPackages =
        {
            "com.unity.xr.management",
            "com.unity.xr.openxr",
            "com.unity.inputsystem"
        };

        [MenuItem("MemoryRoom/Install XR Packages")]
        public static void InstallPackagesMenu() => InstallPackages();

        public static void InstallPackages()
        {
            foreach (string package in RequiredPackages)
            {
                Debug.Log("MemoryRoom: installing " + package);
                AddRequest request = Client.Add(package);
                while (!request.IsCompleted) Thread.Sleep(100);
                if (request.Status == StatusCode.Failure)
                    throw new InvalidOperationException($"Could not install {package}: {request.Error?.message}");
            }
            AssetDatabase.Refresh();
            Debug.Log("MemoryRoom: XR packages installed successfully.");
        }

        [MenuItem("MemoryRoom/Create Demo Scene")]
        public static void CreateDemoSceneMenu() => CreateDemoScene();

        [MenuItem("MemoryRoom/Configure OpenXR for Quest")]
        public static void ConfigureOpenXRMenu() => ConfigureOpenXR();

        public static void CreateDemoScene()
        {
            const string scenePath = "Assets/Scenes/MemoryRoomDemo.unity";
            Directory.CreateDirectory("Assets/Scenes");
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var runtime = new GameObject("MemoryRoom Runtime");
            runtime.AddComponent<MemoryRoomRuntime>();
            EditorSceneManager.SaveScene(scene, scenePath);

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scenePath, true) };
            PlayerSettings.companyName = "MultiModality Lab";
            PlayerSettings.productName = "NESTRA Voice";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.group5.nestravoice");
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            AssetDatabase.SaveAssets();
            Debug.Log("MemoryRoom: demo scene created at " + scenePath);
        }

        public static void ConfigureOpenXR()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            {
                Debug.LogWarning(
                    "MEMORYROOM_ANDROID_MODULE_MISSING: Install Android Build Support, Android SDK & NDK Tools, " +
                    "and OpenJDK for this Unity editor in Unity Hub. Then run MemoryRoom > Configure OpenXR for Quest.");
                return;
            }

            string[] settingsGuids = AssetDatabase.FindAssets("t:XRGeneralSettingsPerBuildTarget");
            XRGeneralSettingsPerBuildTarget perTarget;
            if (settingsGuids.Length == 0)
            {
                const string settingsDirectory = "Assets/XR/Settings";
                const string settingsPath = settingsDirectory + "/XRGeneralSettingsPerBuildTarget.asset";
                Directory.CreateDirectory(settingsDirectory);
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(perTarget, settingsPath);
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, perTarget, true);
            }
            else
            {
                string settingsPath = AssetDatabase.GUIDToAssetPath(settingsGuids[0]);
                perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(settingsPath);
            }

            if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
                perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);

            XRGeneralSettings androidSettings = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            bool assigned = XRPackageMetadataStore.AssignLoader(
                androidSettings.Manager,
                "UnityEngine.XR.OpenXR.OpenXRLoader",
                BuildTargetGroup.Android);

            if (!assigned && !XRPackageMetadataStore.IsLoaderAssigned(
                    "UnityEngine.XR.OpenXR.OpenXRLoader", BuildTargetGroup.Android))
                throw new InvalidOperationException("OpenXR Loader could not be assigned for Android.");

            OpenXRSettings openXR = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (openXR == null)
                throw new InvalidOperationException("Android OpenXR settings were not generated.");

            OculusTouchControllerProfile touch = openXR.GetFeature<OculusTouchControllerProfile>();
            MetaQuestFeature quest = openXR.GetFeature<MetaQuestFeature>();
            // Quest 3 ships Touch Plus controllers; enable every Quest profile so input binds on any model.
            MetaQuestTouchPlusControllerProfile touchPlus = openXR.GetFeature<MetaQuestTouchPlusControllerProfile>();
            MetaQuestTouchProControllerProfile touchPro = openXR.GetFeature<MetaQuestTouchProControllerProfile>();
            if (touch != null) touch.enabled = true;
            if (touchPlus != null) touchPlus.enabled = true;
            if (touchPro != null) touchPro.enabled = true;
            if (quest != null) quest.enabled = true;

            EditorUtility.SetDirty(perTarget);
            EditorUtility.SetDirty(androidSettings);
            EditorUtility.SetDirty(openXR);
            AssetDatabase.SaveAssets();
            Debug.Log("MEMORYROOM_OPENXR_QUEST_CONFIGURED");
        }

        public static void ValidateProject()
        {
            CreateDemoScene();
            ConfigureOpenXR();
            string[] guids = AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets/MemoryRoom" });
            if (guids.Length < 2) throw new InvalidOperationException("MemoryRoom scripts were not imported.");
            if (!File.Exists("Assets/Scenes/MemoryRoomDemo.unity"))
                throw new InvalidOperationException("Demo scene was not created.");
            Debug.Log("MEMORYROOM_VALIDATION_OK");
        }

        [MenuItem("NESTRA/Build Quest APK")]
        public static void BuildQuestApk()
        {
            ValidateProject();
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
                throw new InvalidOperationException("Android Build Support is missing from this Unity installation.");

            if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
                throw new InvalidOperationException("Unity could not switch the active build target to Android.");

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.group5.nestravoice");
            PlayerSettings.productName = "NESTRA Voice";
            PlayerSettings.bundleVersion = "0.1.0";
            PlayerSettings.Android.bundleVersionCode = 1;

            const string outputDirectory = "Builds/Quest";
            const string outputPath = outputDirectory + "/NESTRA-Voice-Quest.apk";
            Directory.CreateDirectory(outputDirectory);
            var options = new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/MemoryRoomDemo.unity" },
                locationPathName = outputPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.Development,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("Quest APK build failed: " + report.summary.result);
            Debug.Log("NESTRA_QUEST_APK_READY:" + Path.GetFullPath(outputPath));
        }
    }
}
