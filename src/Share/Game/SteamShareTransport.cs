using System;
using System.Runtime.InteropServices;
using Steamworks;

namespace PuckMusicPlayer.Share.Game
{
    /// <summary>
    /// Sends share messages straight to another Steam user with Steam's peer-to-peer networking
    /// (ISteamNetworkingMessages), relayed by Steam so no ports need opening. The game server never sees them,
    /// so this works on any server, modded or not, and with friends who aren't on a server at all.
    /// Puck itself doesn't use this API (its game traffic goes through Unity Transport), so the mod has it to itself.
    /// </summary>
    internal sealed class SteamShareTransport : IShareTransport, IDisposable
    {
        /// <summary>Our own channel number, in case another mod uses the API too.</summary>
        public const int Channel = 0x504D; // "PM"

        private const int SendFlags = Constants.k_nSteamNetworkingSend_Reliable | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

        private readonly IntPtr[] incoming = new IntPtr[64];
        private Callback<SteamNetworkingMessagesSessionRequest_t> sessionRequest;
        private Callback<SteamNetworkingMessagesSessionFailed_t> sessionFailed;

        /// <summary>Asked when someone opens a session with us; return true to accept it.</summary>
        public Func<ulong, bool> ShouldAccept { get; set; }

        /// <summary>A message for us arrived.</summary>
        public event Action<ulong, byte[]> MessageReceived;

        /// <summary>The connection to a peer broke and Steam gave up on it.</summary>
        public event Action<ulong, string> PeerLost;

        public ulong LocalId { get; private set; }

        public static SteamShareTransport TryCreate()
        {
            if (!SteamManager.IsInitialized || ApplicationManager.IsDedicatedGameServer)
            {
                return null;
            }
            SteamShareTransport transport = new SteamShareTransport();
            transport.LocalId = SteamUser.GetSteamID().m_SteamID;
            transport.sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(transport.OnSessionRequest);
            transport.sessionFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(transport.OnSessionFailed);
            // Steam caps each connection at 256 KB/s by default, which makes a song take most of a minute.
            SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, 4 * 1024 * 1024);
            SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, 2 * 1024 * 1024);
            SteamNetworkingUtils.InitRelayNetworkAccess();
            return transport;
        }

        public bool Send(ulong peer, byte[] message)
        {
            SteamNetworkingIdentity identity = Identity(peer);
            GCHandle pinned = GCHandle.Alloc(message, GCHandleType.Pinned);
            EResult result;
            try
            {
                result = SteamNetworkingMessages.SendMessageToUser(ref identity, pinned.AddrOfPinnedObject(), (uint)message.Length, SendFlags, Channel);
            }
            finally
            {
                pinned.Free();
            }
            if (result == EResult.k_EResultOK)
            {
                return true;
            }
            if (result == EResult.k_EResultLimitExceeded)
            {
                return false;
            }
            // Anything else won't fix itself by retrying: drop the message, and let the transfer fail.
            PeerLost?.Invoke(peer, "Steam couldn't reach them (" + result + ")");
            return true;
        }

        /// <summary>Hands every waiting message to <see cref="MessageReceived"/>. Call it every frame.</summary>
        public void Poll()
        {
            for (int round = 0; round < 16; round++)
            {
                int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, incoming, incoming.Length);
                for (int i = 0; i < count; i++)
                {
                    IntPtr pointer = incoming[i];
                    ulong from;
                    byte[] data;
                    try
                    {
                        SteamNetworkingMessage_t message = SteamNetworkingMessage_t.FromIntPtr(pointer);
                        from = message.m_identityPeer.GetSteamID64();
                        data = new byte[message.m_cbSize];
                        Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
                    }
                    finally
                    {
                        SteamNetworkingMessage_t.Release(pointer);
                    }
                    try
                    {
                        MessageReceived?.Invoke(from, data);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.Exception("Share message handler failed", e);
                    }
                }
                if (count < incoming.Length)
                {
                    return;
                }
            }
        }

        /// <summary>One-way delay to a peer in seconds (half the round trip), or 0.05 if Steam doesn't know yet.</summary>
        public double OneWaySeconds(ulong peer)
        {
            try
            {
                SteamNetworkingIdentity identity = Identity(peer);
                ESteamNetworkingConnectionState state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out SteamNetConnectionRealTimeStatus_t status);
                if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected && status.m_nPing > 0)
                {
                    return status.m_nPing / 2000.0;
                }
            }
            catch (Exception)
            {
            }
            return 0.05;
        }

        public void Close(ulong peer)
        {
            SteamNetworkingIdentity identity = Identity(peer);
            SteamNetworkingMessages.CloseSessionWithUser(ref identity);
        }

        public void Dispose()
        {
            sessionRequest?.Dispose();
            sessionRequest = null;
            sessionFailed?.Dispose();
            sessionFailed = null;
        }

        private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
        {
            SteamNetworkingIdentity identity = request.m_identityRemote;
            ulong peer = identity.GetSteamID64();
            bool accept = false;
            try
            {
                accept = ShouldAccept?.Invoke(peer) ?? false;
            }
            catch (Exception e)
            {
                Plugin.Log.Exception("Share session check failed", e);
            }
            // Not accepting just lets the request lapse: the other side's messages are dropped.
            if (accept)
            {
                SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
            }
        }

        private void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t failure)
        {
            ulong peer = failure.m_info.m_identityRemote.GetSteamID64();
            string reason = failure.m_info.m_szEndDebug;
            PeerLost?.Invoke(peer, string.IsNullOrEmpty(reason) ? "The connection was lost" : "The connection was lost (" + reason + ")");
        }

        private static SteamNetworkingIdentity Identity(ulong peer)
        {
            SteamNetworkingIdentity identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(peer);
            return identity;
        }

        private static void SetGlobalInt(ESteamNetworkingConfigValue key, int value)
        {
            GCHandle pinned = GCHandle.Alloc(value, GCHandleType.Pinned);
            try
            {
                SteamNetworkingUtils.SetConfigValue(key, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, pinned.AddrOfPinnedObject());
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not raise Steam's send rate for sharing: " + e.Message);
            }
            finally
            {
                pinned.Free();
            }
        }
    }
}
