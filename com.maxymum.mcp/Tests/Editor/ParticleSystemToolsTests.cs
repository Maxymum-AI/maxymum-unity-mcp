// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using System.Threading.Tasks;
using Maxymum.Mcp.Tools;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Maxymum.Mcp.Editor.Tests
{
    [TestFixture]
    public class ParticleSystemToolsTests : ToolTestBase
    {
        GameObject CreatePsGo()
        {
            AssertSuccess(ParticleSystemTools.Create("PS", null, _root));
            return _root.GetComponentInChildren<ParticleSystem>().gameObject;
        }

        [Test]
        public void Create_AddsParticleSystem()
        {
            var info = ParseJson(ParticleSystemTools.Create("PS", null, _root));
            Assert.IsNotNull(info["path"]);
            Assert.IsNotNull(_root.GetComponentInChildren<ParticleSystem>());
        }

        [Test]
        public void SetMain_AppliesValues()
        {
            var go = CreatePsGo();
            AssertSuccess(ParticleSystemTools.SetMain(go, looping: true, maxParticles: 500, startSpeed: 7f));

            var ps = go.GetComponent<ParticleSystem>();
            Assert.IsTrue(ps.main.loop);
            Assert.AreEqual(500, ps.main.maxParticles);
            Assert.AreEqual(7f, ps.main.startSpeed.constant, 0.001f);
        }

        [Test]
        public void SetMain_BadSimulationSpace_ReturnsInvalidArgument()
        {
            var go = CreatePsGo();
            AssertError(ParticleSystemTools.SetMain(go, simulationSpace: "Nowhere"), "InvalidArgument");
        }

        [Test]
        public void SetEmission_SetsRateAndBursts()
        {
            var go = CreatePsGo();
            var bursts = new JArray { new JObject { ["time"] = 0f, ["count"] = 10 } };
            AssertSuccess(ParticleSystemTools.SetEmission(go, enabled: true, rateOverTime: 5f, bursts: bursts));

            var ps = go.GetComponent<ParticleSystem>();
            Assert.IsTrue(ps.emission.enabled);
            Assert.AreEqual(5f, ps.emission.rateOverTime.constant, 0.001f);
            Assert.AreEqual(1, ps.emission.burstCount);
        }

        [Test]
        public void SetShape_AppliesShape()
        {
            var go = CreatePsGo();
            AssertSuccess(ParticleSystemTools.SetShape(go, "Sphere", radius: 3f));
            Assert.AreEqual(ParticleSystemShapeType.Sphere, go.GetComponent<ParticleSystem>().shape.shapeType);
        }

        [Test]
        public void SetShape_BadShape_ReturnsInvalidArgument()
        {
            var go = CreatePsGo();
            AssertError(ParticleSystemTools.SetShape(go, "NotAShape"), "InvalidArgument");
        }

        [Test]
        public void SetColorOverLifetime_TooFewKeys_ReturnsInvalidArgument()
        {
            var go = CreatePsGo();
            var ck = new JArray { new JObject { ["time"] = 0f, ["r"] = 1f, ["g"] = 0f, ["b"] = 0f } };
            var ak = new JArray { new JObject { ["time"] = 0f, ["alpha"] = 1f } };
            AssertError(ParticleSystemTools.SetColorOverLifetime(go, ck, ak), "InvalidArgument");
        }

        [Test]
        public void SetColorOverLifetime_Applies()
        {
            var go = CreatePsGo();
            var ck = new JArray
            {
                new JObject { ["time"] = 0f, ["r"] = 1f, ["g"] = 0f, ["b"] = 0f },
                new JObject { ["time"] = 1f, ["r"] = 0f, ["g"] = 0f, ["b"] = 1f }
            };
            var ak = new JArray
            {
                new JObject { ["time"] = 0f, ["alpha"] = 1f },
                new JObject { ["time"] = 1f, ["alpha"] = 0f }
            };
            AssertSuccess(ParticleSystemTools.SetColorOverLifetime(go, ck, ak));
            Assert.IsTrue(go.GetComponent<ParticleSystem>().colorOverLifetime.enabled);
        }

        [Test]
        public void SetSizeOverLifetime_Applies()
        {
            var go = CreatePsGo();
            var keys = new JArray
            {
                new JObject { ["time"] = 0f, ["value"] = 0f },
                new JObject { ["time"] = 1f, ["value"] = 1f }
            };
            AssertSuccess(ParticleSystemTools.SetSizeOverLifetime(go, keys, multiplier: 2f));
            Assert.IsTrue(go.GetComponent<ParticleSystem>().sizeOverLifetime.enabled);
        }

        [Test]
        public void Get_ReturnsExpectedShape()
        {
            var go = CreatePsGo();
            var info = ParseJson(ParticleSystemTools.Get(go));
            Assert.IsNotNull(info["main"]);
            Assert.IsNotNull(info["emission"]);
            Assert.IsNotNull(info["shape"]);
        }

        [Test]
        public void PlaySimulate_Succeeds()
        {
            var go = CreatePsGo();
            AssertSuccess(ParticleSystemTools.Play(go, simulateTime: 0.5f));
            AssertSuccess(ParticleSystemTools.Stop(go));
        }

        [Test]
        public async Task Get_NoParticleSystem_ReturnsNotFound()
        {
            var go = Spawn("noPs", _root.transform);
            var result = await InvokeAsync(
                typeof(ParticleSystemTools).GetMethod(nameof(ParticleSystemTools.Get)),
                new { gameObjectPath = PathOf(go) });
            AssertError(result, "NotFound");
        }
    }
}
