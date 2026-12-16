using System.Buffers.Binary;
using System.Net.Sockets;

namespace Cefiro.Ipc;

/// <summary>Quién está al otro lado de un socket Unix (lo dice el núcleo de Linux, no el cliente).</summary>
public readonly record struct UnixPeerCredentials(int Pid, uint Uid, uint Gid)
{
    private const int SolSocket = 1;   // SOL_SOCKET en Linux
    private const int SoPeerCred = 17; // SO_PEERCRED en Linux

    /// <summary>Lee SO_PEERCRED: pid, uid y gid del proceso que se ha conectado.</summary>
    public static bool TryGet(Socket socket, out UnixPeerCredentials credentials)
    {
        credentials = default;
        Span<byte> buffer = stackalloc byte[12];
        try
        {
            if (socket.GetRawSocketOption(SolSocket, SoPeerCred, buffer) < 12)
                return false;
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException or ObjectDisposedException)
        {
            return false;
        }

        credentials = new UnixPeerCredentials(
            BinaryPrimitives.ReadInt32LittleEndian(buffer),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..]));
        return true;
    }
}

/// <summary>
/// Quién puede hablar con el servicio en Linux. Equivale a los permisos del pipe en Windows
/// (SYSTEM, administradores y usuarios interactivos):
///  - root y el propio usuario del servicio;
///  - los miembros del grupo «cefiro»;
///  - quien tenga abierta una sesión local en el PC (según systemd-logind), no una remota por SSH.
/// </summary>
public sealed class UnixPeerAuthorizer
{
    public const string GroupName = "cefiro";

    private readonly string _root;

    /// <param name="root">Raíz del sistema de archivos (las pruebas usan una carpeta falsa).</param>
    public UnixPeerAuthorizer(string root = "/")
    {
        _root = root;
    }

    public bool IsAllowed(UnixPeerCredentials peer, out string reason)
    {
        if (peer.Uid == 0)
        {
            reason = "root";
            return true;
        }

        if (peer.Uid == IpcEndpoint.CurrentUid())
        {
            reason = "mismo usuario que el servicio";
            return true;
        }

        if (GroupGid(GroupName) is { } gid && ProcessHasGroup(peer, gid))
        {
            reason = $"grupo {GroupName}";
            return true;
        }

        if (HasLocalSession(peer.Uid))
        {
            reason = "sesión local";
            return true;
        }

        reason = $"el usuario {peer.Uid} no tiene una sesión local ni está en el grupo «{GroupName}»";
        return false;
    }

    /// <summary>GID de un grupo según /etc/group (null si no existe).</summary>
    internal uint? GroupGid(string name)
    {
        try
        {
            foreach (var line in File.ReadLines(Combine("etc/group")))
            {
                var parts = line.Split(':');
                if (parts.Length >= 3 && parts[0] == name && uint.TryParse(parts[2], out var gid))
                    return gid;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return null;
    }

    /// <summary>¿El proceso del cliente tiene ese grupo (principal o suplementario)?</summary>
    internal bool ProcessHasGroup(UnixPeerCredentials peer, uint gid)
    {
        if (peer.Gid == gid)
            return true;

        try
        {
            foreach (var line in File.ReadLines(Combine($"proc/{peer.Pid}/status")))
            {
                if (!line.StartsWith("Groups:", StringComparison.Ordinal))
                    continue;

                foreach (var g in line[7..].Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (uint.TryParse(g, out var value) && value == gid)
                        return true;
                }

                break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return false;
    }

    /// <summary>
    /// ¿Tiene el usuario una sesión local activa? Se leen los ficheros de systemd-logind
    /// (/run/systemd/sessions/*): UID, REMOTE=0 (no SSH) y CLASS=user (no la pantalla de acceso).
    /// </summary>
    internal bool HasLocalSession(uint uid)
    {
        var directory = Combine("run/systemd/sessions");
        if (!Directory.Exists(directory))
            return false;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (file.EndsWith(".ref", StringComparison.Ordinal))
                    continue;

                uint? sessionUid = null;
                var remote = false;
                var userClass = true;
                var state = "";
                foreach (var line in File.ReadLines(file))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    var key = line[..eq];
                    var value = line[(eq + 1)..];
                    switch (key)
                    {
                        case "UID" when uint.TryParse(value, out var u):
                            sessionUid = u;
                            break;
                        case "REMOTE":
                            remote = value == "1";
                            break;
                        case "CLASS":
                            userClass = value is "user" or "user-early" or "user-incomplete";
                            break;
                        case "STATE":
                            state = value;
                            break;
                    }
                }

                if (sessionUid == uid && !remote && userClass && state is "" or "active" or "online")
                    return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return false;
    }

    private string Combine(string relative) => Path.Combine(_root, relative);
}
