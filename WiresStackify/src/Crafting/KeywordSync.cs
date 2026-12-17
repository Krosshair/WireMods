using System;
using System.Collections.Generic;
using HarmonyLib;

namespace WiresStackify.Crafting
{
    internal static class StackifyKeywordSync
    {
        private const string RequestRpc =
            "WireStackify_KeywordRequest";

        private const string ConfigRpc =
            "WireStackify_Keywords";

        private static readonly Dictionary<string, string[]>
            ServerKeywords =
                new Dictionary<string, string[]>(
                    StringComparer.Ordinal);

        private static bool _registered;

        internal static bool ServerEnforced
        {
            get;
            private set;
        }

        internal static string[] GetKeywords(
            string routeId,
            string[] localValues)
        {
            string[] serverValues;
            if (ServerEnforced &&
                routeId != null &&
                ServerKeywords.TryGetValue(
                    routeId,
                    out serverValues))
                return serverValues;

            return localValues ?? new string[0];
        }

        internal static void Register()
        {
            if (_registered ||
                ZRoutedRpc.instance == null)
                return;

            ZRoutedRpc.instance.Register(
                RequestRpc,
                new Action<long>(
                    OnConfigRequested));

            ZRoutedRpc.instance.Register(
                ConfigRpc,
                new Action<long, ZPackage>(
                    OnConfigReceived));

            _registered = true;
        }

        internal static void RequestFromServer()
        {
            if (ZNet.instance == null ||
                ZNet.instance.IsServer() ||
                ZRoutedRpc.instance == null)
                return;

            ZRoutedRpc.instance.InvokeRoutedRPC(
                RequestRpc);
        }

        internal static void NotifyLocalKeywordChanged()
        {
            StackifyContainerRegistry.Invalidate();

            if (ZNet.instance == null ||
                !ZNet.instance.IsServer() ||
                ZRoutedRpc.instance == null)
                return;

            // Connected clients with the mod can refresh without
            // reconnecting when a host changes a synchronized keyword.
            ZPackage package = BuildPackage();
            ZRoutedRpc.instance.InvokeRoutedRPC(
                ZRoutedRpc.Everybody,
                ConfigRpc,
                package);
        }

        internal static void Reset()
        {
            _registered = false;
            ServerEnforced = false;
            ServerKeywords.Clear();
        }

        private static void OnConfigRequested(
            long sender)
        {
            if (ZNet.instance == null ||
                !ZNet.instance.IsServer() ||
                ZRoutedRpc.instance == null)
                return;

            ZRoutedRpc.instance.InvokeRoutedRPC(
                sender,
                ConfigRpc,
                BuildPackage());
        }

        private static ZPackage BuildPackage()
        {
            var package = new ZPackage();
            var routes =
                new List<StackifyRouteDefinition>(
                    StackifyRouteRegistry.All);
            var sharedGroups =
                new List<StackifySharedRouteGroup>(
                    StackifySharedRouteRegistry.All);

            package.Write(
                routes.Count + sharedGroups.Count);

            for (int i = 0; i < routes.Count; i++)
            {
                StackifyRouteDefinition route = routes[i];
                WriteKeywordSet(
                    package,
                    route.Id,
                    route.KeywordEntry);
            }

            for (int i = 0; i < sharedGroups.Count; i++)
            {
                StackifySharedRouteGroup group =
                    sharedGroups[i];

                WriteKeywordSet(
                    package,
                    group.SyncId,
                    group.KeywordEntry);
            }

            return package;
        }

        private static void WriteKeywordSet(
            ZPackage package,
            string id,
            BepInEx.Configuration.ConfigEntry<string> entry)
        {
            package.Write(id ?? "");

            // Three strings a route, as before; names past the third ride along in it.
            string[] names = StackifyModConfig.Split(entry != null ? entry.Value : "");
            package.Write(names.Length > 0 ? names[0] : "");
            package.Write(names.Length > 1 ? names[1] : "");
            package.Write(names.Length > 2 ? string.Join(", ", names, 2, names.Length - 2) : "");
        }

        private static void OnConfigReceived(
            long sender,
            ZPackage package)
        {
            if (ZNet.instance == null ||
                ZNet.instance.IsServer() ||
                package == null)
                return;

            ServerKeywords.Clear();

            int count = package.ReadInt();
            for (int i = 0; i < count; i++)
            {
                string id = package.ReadString();
                string[] keywords = StackifyModConfig.Split(
                    package.ReadString() + "," + package.ReadString() + "," + package.ReadString());

                if (!string.IsNullOrEmpty(id))
                    ServerKeywords[id] = keywords;
            }

            ServerEnforced = true;
            StackifyContainerRegistry.ReindexAll();

            if (StackifyCraftingPlugin.Log != null)
            {
                StackifyCraftingPlugin.Log.LogInfo(
                    "Using " +
                    ServerKeywords.Count +
                    " station/tool chest keyword(s) from the server.");
            }
        }
    }

    [HarmonyPatch(typeof(ZNet), "Awake")]
    internal static class StackifyZNetAwakeKeywordSyncPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            StackifyKeywordSync.Reset();
            StackifyKeywordSync.Register();
        }
    }

    [HarmonyPatch(typeof(ZNet), "RPC_PeerInfo")]
    internal static class StackifyZNetPeerInfoKeywordSyncPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            StackifyKeywordSync.Register();
            StackifyKeywordSync.RequestFromServer();
        }
    }
}
