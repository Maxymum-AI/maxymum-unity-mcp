// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Editor.Unity.Skills
{
    public sealed class SkillInfo
    {
        public string Name { get; }
        public string Description { get; }
        public string FilePath { get; }
        public string Body { get; }

        public SkillInfo(string name, string description, string filePath, string body)
        {
            Name = name;
            Description = description;
            FilePath = filePath;
            Body = body;
        }
    }
}
