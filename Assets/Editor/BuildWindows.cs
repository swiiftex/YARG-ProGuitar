using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Editor
{
    /// <summary>
    /// Command-line friendly Windows build. Run with:
    /// Unity.exe -batchmode -nographics -quit -projectPath &lt;project&gt; -buildTarget Win64
    ///   -executeMethod Editor.BuildWindows.Build [-buildOutput &lt;folder&gt;]
    /// </summary>
    public static class BuildWindows
    {
        private const string DEFAULT_OUTPUT = "Build/Windows";
        private const string EXECUTABLE_NAME = "YARG.exe";

        [MenuItem("File/Build Windows (to Build folder)", false, 221)]
        public static void BuildFromMenu()
        {
            Build();
        }

        public static void Build()
        {
            string output = GetArgument("-buildOutput") ?? DEFAULT_OUTPUT;
            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            string outputPath = Path.GetFullPath(Path.Combine(projectRoot, output, EXECUTABLE_NAME));
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            };

            Debug.Log($"Building Windows player to {outputPath} with {scenes.Length} scenes");
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;

            Debug.Log($"Build {summary.result}: {summary.totalSize / (1024 * 1024)} MB, {summary.totalErrors} errors, {summary.totalWarnings} warnings, took {summary.totalTime}");

            if (summary.result != BuildResult.Succeeded && Application.isBatchMode)
            {
                EditorApplication.Exit(1);
            }
        }

        private static string GetArgument(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }
    }
}
