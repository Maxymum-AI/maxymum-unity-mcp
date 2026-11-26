// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Maxymum.Mcp.Editor.Unity
{
    /// <summary>Renders a model from six orthographic angles into one 3x2 PNG grid.</summary>
    internal static class ModelPreviewRenderer
    {
        /// <summary>Render the model from six sides into one PNG grid.</summary>
        public static byte[] RenderSixViews(GameObject asset, int viewSize, float padding, out string error)
        {
            error = null;
            if (asset == null) { error = "asset is null"; return null; }

            var previewScene = EditorSceneManager.NewPreviewScene();
            GameObject instance = null;
            GameObject cameraGO = null;
            GameObject keyLight = null;
            GameObject fillLight = null;
            Texture2D combined = null;
            RenderTexture rt = null;
            var prevActive = RenderTexture.active;

            try
            {
                instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
                if (instance == null) instance = Object.Instantiate(asset);
                if (instance == null) { error = "failed to instantiate asset"; return null; }

                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                instance.transform.localScale = Vector3.one;
                SceneManager.MoveGameObjectToScene(instance, previewScene);

                var renderers = instance.GetComponentsInChildren<Renderer>();
                if (renderers.Length == 0) { error = "asset contains no Renderer components"; return null; }

                var bounds = renderers[0].bounds;
                for (var i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);

                var maxExtent = Mathf.Max(bounds.extents.x, Mathf.Max(bounds.extents.y, bounds.extents.z));
                if (maxExtent < 1e-4f) maxExtent = 0.5f;
                var orthoSize = maxExtent * padding;
                var camDistance = maxExtent * 4f + 1f;

                cameraGO = new GameObject("__SixViewCamera") { hideFlags = HideFlags.HideAndDontSave };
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

                keyLight = new GameObject("__SixViewKey") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(keyLight, previewScene);
                var kl = keyLight.AddComponent<Light>();
                kl.type = LightType.Directional;
                kl.intensity = 1.0f;
                keyLight.transform.rotation = Quaternion.Euler(45f, -30f, 0f);

                fillLight = new GameObject("__SixViewFill") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(fillLight, previewScene);
                var fl = fillLight.AddComponent<Light>();
                fl.type = LightType.Directional;
                fl.intensity = 0.6f;
                fillLight.transform.rotation = Quaternion.Euler(-30f, 150f, 0f);

                var views = new (string name, Vector3 dir, Vector3 up, int col, int row)[]
                {
                    ("Top",    new Vector3( 0,  1,  0), Vector3.forward, 0, 1),
                    ("Front",  new Vector3( 0,  0, -1), Vector3.up,      1, 1),
                    ("Right",  new Vector3( 1,  0,  0), Vector3.up,      2, 1),
                    ("Bottom", new Vector3( 0, -1,  0), Vector3.back,    0, 0),
                    ("Back",   new Vector3( 0,  0,  1), Vector3.up,      1, 0),
                    ("Left",   new Vector3(-1,  0,  0), Vector3.up,      2, 0),
                };

                const int cols = 3;
                const int rows = 2;
                combined = new Texture2D(viewSize * cols, viewSize * rows, TextureFormat.RGBA32, false);

                rt = new RenderTexture(viewSize, viewSize, 24, RenderTextureFormat.ARGB32);
                rt.Create();

                foreach (var view in views)
                {
                    cameraGO.transform.position = bounds.center + view.dir * camDistance;
                    cameraGO.transform.LookAt(bounds.center, view.up);

                    camera.targetTexture = rt;
                    camera.Render();
                    camera.targetTexture = null;

                    RenderTexture.active = rt;
                    combined.ReadPixels(new Rect(0, 0, viewSize, viewSize),
                        view.col * viewSize, view.row * viewSize, false);
                }

                combined.Apply(false);
                return combined.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (rt != null) Object.DestroyImmediate(rt);
                if (combined != null) Object.DestroyImmediate(combined);
                if (instance != null) Object.DestroyImmediate(instance);
                if (cameraGO != null) Object.DestroyImmediate(cameraGO);
                if (keyLight != null) Object.DestroyImmediate(keyLight);
                if (fillLight != null) Object.DestroyImmediate(fillLight);
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }
    }
}
