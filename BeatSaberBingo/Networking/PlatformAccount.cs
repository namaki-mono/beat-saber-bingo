using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Zenject;

namespace BeatSaberBingo.Networking
{
    /// <summary>
    /// Reads the player's platform account on any supported game version. Up to 1.40 the game binds
    /// <c>IPlatformUserModel</c>; from 1.44 it binds <c>OculusStudios.Platform.Core.IPlatform</c> instead.
    /// Both are looked up by name, so one DLL runs on both. Either way the result is the game's own
    /// <see cref="UserInfo"/>, so player ids keep their "steam:123" form across versions.
    /// </summary>
    internal sealed class PlatformAccount
    {
        private static readonly Type UserModelType = Type.GetType("IPlatformUserModel, PlatformUserModel");
        private static readonly Type PlatformType = Type.GetType("OculusStudios.Platform.Core.IPlatform, OculusStudios.Platform.Core");
        private static readonly Type PlatformUserType = Type.GetType("OculusStudios.Platform.Core.IPlatformUser, OculusStudios.Platform.Core");

        private readonly object _userModel;
        private readonly object _platform;

        public PlatformAccount(DiContainer container)
        {
            if (UserModelType != null) _userModel = container.TryResolve(UserModelType);
            if (_userModel == null && PlatformType != null) _platform = container.TryResolve(PlatformType);
            if (_userModel == null && _platform == null) Plugin.Log.Warn("No platform account service found in this game version.");
        }

        /// <summary>The player's account, or null when the game can't say.</summary>
        public async Task<UserInfo> GetUserAsync()
        {
            if (_userModel != null)
            {
                var method = UserModelType.GetMethod("GetUserInfo", new[] { typeof(CancellationToken) });
                return await (Task<UserInfo>)method.Invoke(_userModel, new object[] { CancellationToken.None });
            }
            if (_platform != null) return FromPlatform();
            return null;
        }

        private UserInfo FromPlatform()
        {
            const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;
            string key = (string)PlatformType.GetProperty("key", Public).GetValue(_platform);
            object user = PlatformType.GetProperty("user", Public).GetValue(_platform);
            if (user == null) return null;
            ulong id = (ulong)PlatformUserType.GetProperty("userId", Public).GetValue(user);
            string name = (string)PlatformUserType.GetProperty("displayName", Public).GetValue(user);

            // The same mapping the game uses for its own multiplayer (Networking, InitAuthenticationTokenProvider).
            UserInfo.Platform platform;
            switch (key)
            {
                case "steam": platform = UserInfo.Platform.Steam; break;
                case "oculus":
                case "oculus-mock": platform = UserInfo.Platform.Oculus; break;
                case "mock": platform = UserInfo.Platform.Test; break;
                default:
                    Plugin.Log.Warn($"Unknown platform \"{key}\".");
                    return null;
            }
            return id == 0 ? null : new UserInfo(platform, id.ToString(), name);
        }
    }
}
