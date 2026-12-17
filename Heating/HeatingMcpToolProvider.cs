using System;
using System.Collections.Generic;
using MyPlugin.Mcp;
using MyPlugin.Mcp.Protocol;

namespace MyPlugin.Heating;

/// <summary>Модуль Отопления: своих MCP-инструментов пока нет, только сцены PSA-12986 (HeatingIdScenesGenerator).</summary>
public sealed class HeatingMcpToolProvider : IMcpToolProvider
{
    public IReadOnlyList<IMcpDatabaseBinder> DatabaseBinders { get; } = Array.Empty<IMcpDatabaseBinder>();

    public void Register(McpToolRegistry tools, McpCadContext context)
    {
    }
}
