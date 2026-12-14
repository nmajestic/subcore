using UnityEngine;
using Verse;

namespace Subcore.Link;

/// <summary>RimWorld <see cref="Mod"/> entry point that starts the Link host when <c>SUBCORE_LINK_SOCKET</c> is set.</summary>
public sealed class LinkModEntry : Mod
{
    public LinkModEntry(ModContentPack content) : base(content)
    {
        var socketPath = Environment.GetEnvironmentVariable(LinkMarkers.SocketEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(socketPath))
            return;

        try
        {
            var host = new GameObject("Subcore Link Host");
            UnityEngine.Object.DontDestroyOnLoad(host);
            var behaviour = host.AddComponent<LinkBehaviour>();
            LinkSocketServer.Start(socketPath, behaviour);
        }
        catch (Exception ex)
        {
            Log.Error($"[Subcore Link] Failed to initialize Link host: {ex}");
        }
    }
}
