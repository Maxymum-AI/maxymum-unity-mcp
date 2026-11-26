// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEngine;

// Unity makes a MonoScript asset only for a global ScriptableObject in a file of its own name. Without one, FindAssets finds nothing and CreateAsset warns.
public class McpTestScriptableObject : ScriptableObject
{
    public int health = 5;
    public string label = "default";

    // One field per SerializedPropertyType branch, so every conversion path runs.
    public int intField;
    public bool boolField;
    public float floatField;
    public string stringField;
    public LayerMask layerField;
    public Color colorField;
    public McpTestEnum enumField;
    public Vector2 v2Field;
    public Vector3 v3Field;
    public Vector4 v4Field;
    public Quaternion qField = Quaternion.identity;
    public UnityEngine.Object objRefField;
    public int[] intArrayField;
    public McpTestEntry[] structArrayField;  // Generic branch: array of nested structs
    public McpTestWave[] nestedArrayField;   // structs that themselves contain an array
    public AnimationCurve curveField; // AnimationCurve branch
    public Gradient gradientField;    // Gradient branch
    public Bounds boundsField;        // Unsupported branch
}

public enum McpTestEnum { Alpha, Beta, Gamma }

// Nested [Serializable] shapes for the Generic branch. Plain serializable classes need no
// MonoScript asset, so unlike the ScriptableObject above they can share this file.
[System.Serializable]
public class McpTestEntry
{
    public string enemy;
    public int count;
}

[System.Serializable]
public class McpTestWave
{
    public McpTestEntry[] entries;
}
