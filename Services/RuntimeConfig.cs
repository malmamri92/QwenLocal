using System.IO;
using System.Net;
using System.Net.Sockets;

namespace QwenLocal.Services;

/// <summary>
/// Central place to decide which local ports the three processes
/// (llama-server, ToolServer, AgentBackend) use, instead of hardcoding
/// fixed ports and blindly assuming they are free.
/// </summary>
public static class RuntimeConfig
{
    /// <summary>
    /// Returns <paramref name="preferredPort"/> if it is currently free,
    /// otherwise the next free port after it (up to 50 attempts).
    /// </summary>
    public static int FindFreePort(int preferredPort)
    {
        for (var port = preferredPort; port < preferredPort + 50; port++)
        {
            if (IsPortFree(port))
                return port;
        }

        throw new InvalidOperationException(
            $"No free TCP port found starting from {preferredPort}.");
    }

    public static bool IsPortFree(int port)
    {
        try
        {
            using var listener =
                new TcpListener(IPAddress.Loopback, port);

            listener.Start();
            listener.Stop();

            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Locates the AgentBackend directory by walking up from the running
    /// executable's folder (bin/Debug/... at dev time) looking for the
    /// marker file, instead of assuming a fixed relative path.
    /// </summary>
    public static string? FindAgentBackendDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            var candidate = Path.Combine(current.FullName, "AgentBackend");
            var marker = Path.Combine(candidate, "server.py");

            if (File.Exists(marker))
                return candidate;

            current = current.Parent;
        }

        return null;
    }
}
