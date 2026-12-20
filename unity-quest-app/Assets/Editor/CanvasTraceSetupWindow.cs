#if UNITY_EDITOR
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using Debug = UnityEngine.Debug;

namespace CanvasTrace.Editor
{
    /// <summary>
    /// Auto-opening in-Editor Setup & Build Window for CanvasTrace v2.
    /// Automatically rebuilds the updated v2 Passthrough scene, unlocks local HTTP Wi-Fi sync,
    /// compiles the Quest 3S APK, and pushes/launches it over ADB.
    /// </summary>
    [InitializeOnLoad]
    public class CanvasTraceSetupWindow : EditorWindow
    {
        private const string SessionShownKey = "CanvasTrace_SetupWizardAutoShown_v2";

        static CanvasTraceSetupWindow()
        {
            EditorApplication.delayCall += () =>
            {
                if (!SessionState.GetBool(SessionShownKey, false))
                {
                    SessionState.SetBool(SessionShownKey, true);
                    ShowWindow();
                }
            };
        }

        [MenuItem("CanvasTrace/Open Setup & Build Window", priority = 1)]
        [MenuItem("Window/CanvasTrace Setup Wizard")]
        [MenuItem("Assets/Open CanvasTrace Setup Wizard", priority = 1)]
        public static void ShowWindow()
        {
            var win = GetWindow<CanvasTraceSetupWindow>(utility: false, title: "CanvasTrace Quest 3S");
            win.minSize = new Vector2(460f, 380f);
            win.Show();
            win.Focus();
        }

        private void OnGUI()
        {
            GUILayout.Space(10f);
            var titleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 15 };
            GUILayout.Label("CanvasTrace v2 — Meta Quest 3S Builder", titleStyle);
            EditorGUILayout.HelpBox(
                "v2 Upgrade Ready:\n" +
                "• Fixed Wi-Fi Web Portal photo transfer (unlocked Android HTTP + VPN-safe IP sync)\n" +
                "• Free 6DoF Floor Slide & 2-Hand Pinch Zoom/Spin (Hold Grip / Both Grips)\n" +
                "• Grabbable UI Palette + [Y] Summon + Moving-Canvas Live Tracker",
                MessageType.Info);

            GUILayout.Space(8f);

            bool isAndroid = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android;
            GUILayout.Label($"Current Platform: {(isAndroid ? "Android (Ready)" : EditorUserBuildSettings.activeBuildTarget + " (Click Step 1)")}", EditorStyles.miniBoldLabel);

            GUI.backgroundColor = new Color(0.2f, 0.75f, 1f);
            if (GUILayout.Button("1. Ensure Android + Oculus XR + HTTP Wi-Fi Unlocked", GUILayout.Height(38f)))
            {
                ApplyAllQuestSettingsSilently();
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                {
                    EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                }
            }

            GUILayout.Space(6f);

            GUI.backgroundColor = new Color(0.2f, 0.9f, 0.6f);
            if (GUILayout.Button("2. Rebuild v2 Scene Only", GUILayout.Height(38f)))
            {
                CanvasTraceSceneBuilder.BuildCompletePassthroughScene();
            }

            GUILayout.Space(8f);

            GUI.backgroundColor = new Color(1f, 0.42f, 0.52f);
            if (GUILayout.Button("3. ONE-CLICK: Rebuild v2 Scene + Build & Install onto Quest 3S", GUILayout.Height(52f)))
            {
                BuildAndRunOnQuest();
            }

            if (File.Exists("Builds/CanvasTrace-Quest3S.apk"))
            {
                GUILayout.Space(6f);
                GUI.backgroundColor = new Color(0.95f, 0.75f, 0.2f);
                if (GUILayout.Button("4. Push Already-Built APK to Quest 3S (Fast 3s Install)", GUILayout.Height(36f)))
                {
                    TryInstallAndLaunchViaAdb(Path.GetFullPath("Builds/CanvasTrace-Quest3S.apk"));
                }
            }

            GUI.backgroundColor = Color.white;
        }

        private static void EnableOculusLoaderForAndroid()
        {
            XRGeneralSettingsPerBuildTarget buildTargetSettings = null;
            EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out buildTargetSettings);

            if (buildTargetSettings == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:XRGeneralSettingsPerBuildTarget");
                if (guids.Length > 0)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    buildTargetSettings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
                    if (buildTargetSettings != null)
                    {
                        EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, buildTargetSettings, true);
                    }
                }
            }

            if (buildTargetSettings == null) return;

            if (!buildTargetSettings.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
            {
                buildTargetSettings.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            }

            XRManagerSettings manager = buildTargetSettings.ManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            if (manager != null)
            {
                XRPackageMetadataStore.AssignLoader(manager, "Unity.XR.Oculus.OculusLoader", BuildTargetGroup.Android);
                EditorUtility.SetDirty(manager);
                EditorUtility.SetDirty(buildTargetSettings);
            }
        }

        private static void ConfigureMetaOvrProjectConfig()
        {
            OVRProjectConfig config = OVRProjectConfig.CachedProjectConfig;
            if (config == null) return;

            config.targetDeviceTypes.Clear();
            config.targetDeviceTypes.Add(OVRProjectConfig.DeviceType.Quest3);
            config.targetDeviceTypes.Add(OVRProjectConfig.DeviceType.Quest3S);
            config.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Required;
            config.anchorSupport = OVRProjectConfig.AnchorSupport.Enabled;
            config.sceneSupport = OVRProjectConfig.FeatureSupport.Supported;
            config.boundaryVisibilitySupport = OVRProjectConfig.FeatureSupport.Supported;
            config.handTrackingSupport = OVRProjectConfig.HandTrackingSupport.ControllersAndHands;
            config.handTrackingFrequency = OVRProjectConfig.HandTrackingFrequency.HIGH;
            config.handTrackingVersion = OVRProjectConfig.HandTrackingVersion.V2;

            // CRITICAL: Disable Meta's restrictive network_sec_config.xml (cleartextTrafficPermitted=false)
            // so Quest 3S can pull sketches over local Wi-Fi http://192.168.x.x:8787!
            config.enableNSCConfig = false;

            OVRProjectConfig.CommitProjectConfig(config);
        }

        public static void ApplyAllQuestSettingsSilently()
        {
            CanvasTraceSceneBuilder.ApplyQuestSettingsInternal();
            EnableOculusLoaderForAndroid();
            ConfigureMetaOvrProjectConfig();
            AssetDatabase.SaveAssets();
        }

        private static void BuildAndRunOnQuest()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                EditorUtility.DisplayDialog("Switch to Android First", "Click Step 1 first so Unity switches to Android.", "OK");
                return;
            }

            ApplyAllQuestSettingsSilently();

            // Always regenerate the scene before building so latest v2 UI & 6DoF scripts are wired in!
            CanvasTraceSceneBuilder.BuildSceneInternal(showCompletionDialog: false);

            Directory.CreateDirectory("Builds");
            string apkPath = "Builds/CanvasTrace-Quest3S.apk";

            var options = new BuildPlayerOptions
            {
                scenes = new[] { CanvasTraceSceneBuilder.SceneOutputPath },
                locationPathName = apkPath,
                target = BuildTarget.Android,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result == BuildResult.Succeeded)
            {
                TryInstallAndLaunchViaAdb(Path.GetFullPath(apkPath));
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "APK Build Failed",
                    $"Build result: {report.summary.result}\n\nCheck the Console tab for details.",
                    "OK");
            }
        }

        private static void TryInstallAndLaunchViaAdb(string fullApkPath)
        {
            string adbPath = "/opt/homebrew/bin/adb";
            if (!File.Exists(adbPath))
            {
                adbPath = "/Applications/Unity/Hub/Editor/6000.3.30f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb";
            }

            string devicesOut = RunProcess(adbPath, "devices", out _);
            if (devicesOut.Contains("unauthorized"))
            {
                EditorUtility.DisplayDialog(
                    "APK Built! Approve Quest 3S USB Debugging",
                    $"Your APK compiled cleanly and is saved at:\n{fullApkPath}\n\nPut your Quest 3S on, tap 'Always allow' on the USB Debugging prompt, then click yellow Button 4!",
                    "Got It");
                return;
            }

            string installOut = RunProcess(adbPath, $"install -r \"{fullApkPath}\"", out int exitCode);
            if (exitCode == 0 && installOut.Contains("Success"))
            {
                RunProcess(adbPath, "shell am start -n com.canvastrace.quest3s/com.unity3d.player.UnityPlayerGameActivity", out _);
                EditorUtility.DisplayDialog(
                    "Installed & Launched CanvasTrace v2!",
                    "CanvasTrace v2 is now installed and running on your Meta Quest 3S!",
                    "Awesome!");
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "APK Built (Plug in Quest 3S & Click Button 4)",
                    $"APK compiled cleanly to:\n{fullApkPath}\n\nADB status:\n{installOut}\n\nPlug in your Quest 3S and click yellow Button 4 to install in 3 seconds!",
                    "OK");
            }
        }

        private static string RunProcess(string binary, string args, out int exitCode)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = binary,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(30000);
                    exitCode = proc.ExitCode;
                    return (stdout + "\n" + stderr).Trim();
                }
            }
            catch (System.Exception ex)
            {
                exitCode = -1;
                return ex.Message;
            }
        }
    }
}
#endif
