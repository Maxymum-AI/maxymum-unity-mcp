// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

namespace Maxymum.Mcp.Core.Types
{
    internal sealed class McpServerConfig
    {
        private int _port = 3100;
        public int Port
        {
            get => _port;
            set => _port = value < 1 ? 1 : value > 65535 ? 65535 : value;
        }
        /// <summary>
        /// The server's name for programs, sent as <c>serverInfo.name</c>. Client config files
        /// list the server under the same key.
        /// </summary>
        public const string DefaultName = "maxymum-unity";

        public string ServerName { get; set; } = DefaultName;

        /// <summary>The server's default name for people. The <c>_serverName</c> setting starts from it.</summary>
        public const string DefaultTitle = "Maxymum Unity MCP";

        /// <summary>The server's name for people, sent as <c>serverInfo.title</c>.</summary>
        public string ServerTitle { get; set; } = DefaultTitle;

        /// <summary>The package version, sent as <c>serverInfo.version</c>.</summary>
        public string ServerVersion { get; set; }
        public bool LogRequests { get; set; }
        public string[] AllowedOrigins { get; set; } = System.Array.Empty<string>();
        public bool AllowRemoteAccess { get; set; }

        /// <summary>Bearer token every request must carry while AllowRemoteAccess is on.</summary>
        public string AuthToken { get; set; }

        /// <summary>Path segment after /mcp/, unique to the project, so a stale URL on a reassigned port gets 404 instead of the wrong project.</summary>
        public string PathSegment { get; set; }
    }
}
