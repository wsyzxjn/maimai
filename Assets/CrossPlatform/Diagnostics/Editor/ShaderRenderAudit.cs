using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;

public static class ShaderRenderAudit
{
    public static void Run()
    {
        var used = new Dictionary<Shader, HashSet<string>>();
        foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (!material || !material.shader) continue;
            string keywords = string.Join(" ", material.enabledKeywords.Select(keyword => keyword.name).OrderBy(name => name));
            if (keywords.Length == 0) continue;
            if (!used.TryGetValue(material.shader, out var sets)) used[material.shader] = sets = new HashSet<string>();
            sets.Add(keywords);
        }
        int shaders = 0, defaultPasses = 0, materialPasses = 0, empty = 0, errors = 0;
        foreach (string path in Directory.EnumerateFiles("Assets", "*.shader", SearchOption.AllDirectories))
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            var data = ShaderUtil.GetShaderData(shader);
            var variants = new List<string[]> { Array.Empty<string>() };
            if (used.TryGetValue(shader, out var sets)) variants.AddRange(sets.Select(set => set.Split(' ')));
            shaders++;
            for (int i = 0; i < data.SubshaderCount; i++)
            {
                var sub = data.GetSubshader(i);
                for (int j = 0; j < sub.PassCount; j++)
                {
                    var pass = sub.GetPass(j);
                    if (pass.IsGrabPass) continue;
                    foreach (var keys in variants)
                    {
                        // GLES3 returns the linked vertex and fragment stages together.
                        var variant = pass.CompileVariant(ShaderType.Vertex, keys, ShaderCompilerPlatform.GLES3x, BuildTarget.WebGL);
                        if (!variant.Success)
                        {
                            errors++;
                            UnityEngine.Debug.LogError($"{path} [{i}/{j}] {string.Join(" ", keys)}: {string.Join(" | ", variant.Messages.Select(m => m.message))}");
                        }
                        else if (variant.ShaderData.Length == 0) empty++;
                        else if (keys.Length == 0) defaultPasses++;
                        else materialPasses++;
                    }
                }
            }
        }
        UnityEngine.Debug.Log($"GLES3: {shaders} shaders, {defaultPasses} default passes, {materialPasses} material variants, {empty} empty passes, {errors} errors");
        if (errors != 0 || defaultPasses == 0 || empty != 0) throw new BuildFailedException("GLES3 shader audit failed");
    }
}
