// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Render a material on a sphere in a preview scene as a PNG.</summary>
    internal static class MaterialPreviewRenderer
    {
        /// <summary>Render the material preview as a PNG with a transparent background.</summary>
        public static byte[] RenderPreview(Material material, int viewSize, out string error)
        {
            error = null;
            if (material == null) { error = "material is null"; return null; }

            var previewScene = EditorSceneManager.NewPreviewScene();
            GameObject sphere = null;
            GameObject cameraGO = null;
            GameObject keyLight = null;
            GameObject fillLight = null;
            Texture2D combined = null;
            RenderTexture rt = null;
            var prevActive = RenderTexture.active;

            try
            {
                sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.hideFlags = HideFlags.HideAndDontSave;
                Object.DestroyImmediate(sphere.GetComponent<Collider>());
                sphere.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                SceneManager.MoveGameObjectToScene(sphere, previewScene);

                var renderer = sphere.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;

                // The sphere primitive has radius 0.5. Frame it a little looser to avoid clipping.
                const float radius = 0.5f;
                var orthoSize = radius * 1.1f;
                var camDistance = radius * 4f + 1f;

                cameraGO = new GameObject("__MatPreviewCamera") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(cameraGO, previewScene);
                var camera = cameraGO.AddComponent<Camera>();
                camera.orthographic = true;
                camera.orthographicSize = orthoSize;
                camera.aspect = 1f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = camDistance * 4f;
                camera.enabled = false;
                camera.scene = previewScene;

                cameraGO.transform.position = new Vector3(0f, 0f, -camDistance);
                cameraGO.transform.LookAt(Vector3.zero, Vector3.up);

                keyLight = new GameObject("__MatPreviewKey") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(keyLight, previewScene);
                var kl = keyLight.AddComponent<Light>();
                kl.type = LightType.Directional;
                kl.intensity = 1.0f;
                keyLight.transform.rotation = Quaternion.Euler(45f, -30f, 0f);

                fillLight = new GameObject("__MatPreviewFill") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(fillLight, previewScene);
                var fl = fillLight.AddComponent<Light>();
                fl.type = LightType.Directional;
                fl.intensity = 0.6f;
                fillLight.transform.rotation = Quaternion.Euler(-30f, 150f, 0f);

                rt = new RenderTexture(viewSize, viewSize, 24, RenderTextureFormat.ARGB32);
                rt.Create();

                camera.targetTexture = rt;
                camera.Render();
                camera.targetTexture = null;

                RenderTexture.active = rt;
                combined = new Texture2D(viewSize, viewSize, TextureFormat.RGBA32, false);
                combined.ReadPixels(new Rect(0, 0, viewSize, viewSize), 0, 0, false);
                combined.Apply(false);
                return combined.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (rt != null) Object.DestroyImmediate(rt);
                if (combined != null) Object.DestroyImmediate(combined);
                if (sphere != null) Object.DestroyImmediate(sphere);
                if (cameraGO != null) Object.DestroyImmediate(cameraGO);
                if (keyLight != null) Object.DestroyImmediate(keyLight);
                if (fillLight != null) Object.DestroyImmediate(fillLight);
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }
    }
}
