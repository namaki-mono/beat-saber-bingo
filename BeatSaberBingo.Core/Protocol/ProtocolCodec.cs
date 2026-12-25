using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeatSaberBingo.Core.Rooms;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace BeatSaberBingo.Core.Protocol
{
    /// <summary>Error codes on the wire: every <see cref="RoomError"/> (camelCased) plus these protocol-level ones.</summary>
    public static class ErrorCodes
    {
        public const string BadMessage = "badMessage";
        public const string UnsupportedVersion = "unsupportedVersion";
        public const string HelloFirst = "helloFirst";
        public const string AlreadyConnected = "alreadyConnected";
        public const string NotInARoom = "notInARoom";
        public const string AlreadyInARoom = "alreadyInARoom";
        public const string RoomNotFound = "roomNotFound";
        public const string RateLimited = "rateLimited";
        public const string ServerFull = "serverFull";
        public const string NotEnoughMaps = "notEnoughMaps";
        public const string NoMapPool = "noMapPool";
        public const string BeatSaverUnavailable = "beatSaverUnavailable";
        public const string Preparing = "preparing";
        /// <summary>The room exists, but the caster key isn't its own.</summary>
        public const string WrongKey = "wrongKey";
        public const string Internal = "internal";

        public static string From(RoomError error) => Camel(error.ToString());

        internal static string Camel(string name) => char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    /// <summary>
    /// Encodes and decodes protocol messages: <c>{ "v": 2, "t": "submitScore", "d": { … } }</c>.
    /// Decoding is strict and safe for untrusted input: known message types only, no type names from the data,
    /// enums as their names only, and a nesting limit.
    /// </summary>
    public static class ProtocolCodec
    {
        /// <summary>Bump on any breaking change.</summary>
        public const int Version = 4;

        private static readonly Dictionary<string, Type> TypesByName = new Dictionary<string, Type>
        {
            ["hello"] = typeof(HelloMessage),
            ["createRoom"] = typeof(CreateRoomMessage),
            ["joinRoom"] = typeof(JoinRoomMessage),
            ["leaveRoom"] = typeof(LeaveRoomMessage),
            ["listRooms"] = typeof(ListRoomsMessage),
            ["setTeam"] = typeof(SetTeamMessage),
            ["setSettings"] = typeof(SetSettingsMessage),
            ["setMapPool"] = typeof(SetMapPoolMessage),
            ["kick"] = typeof(KickMessage),
            ["startGame"] = typeof(StartGameMessage),
            ["returnToLobby"] = typeof(ReturnToLobbyMessage),
            ["submitScore"] = typeof(SubmitScoreMessage),
            ["setPlaying"] = typeof(SetPlayingMessage),
            ["watchRoom"] = typeof(WatchRoomMessage),
            ["welcome"] = typeof(WelcomeMessage),
            ["room"] = typeof(RoomMessage),
            ["roomList"] = typeof(RoomListMessage),
            ["leftRoom"] = typeof(LeftRoomMessage),
            ["scoreResult"] = typeof(ScoreResultMessage),
            ["error"] = typeof(ErrorMessage),
        };

        private static readonly Dictionary<Type, string> NamesByType = TypesByName.ToDictionary(kv => kv.Value, kv => kv.Key);

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new StringEnumConverter(new CamelCaseNamingStrategy(), allowIntegerValues: false) },
            NullValueHandling = NullValueHandling.Ignore,
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            DateParseHandling = DateParseHandling.None,
            MaxDepth = 16,
        };

        private static readonly JsonSerializer Serializer = JsonSerializer.Create(Settings);

        /// <summary>The wire name of a payload type ("submitScore").</summary>
        public static string NameOf(Type payloadType) => NamesByType[payloadType];

        public static string Encode(object payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (!NamesByType.TryGetValue(payload.GetType(), out var name))
                throw new ArgumentException($"{payload.GetType().Name} is not a protocol message.", nameof(payload));

            var envelope = new JObject
            {
                ["v"] = Version,
                ["t"] = name,
                ["d"] = JObject.FromObject(payload, Serializer)
            };
            return envelope.ToString(Formatting.None);
        }

        /// <summary>
        /// Decodes one frame. On failure returns false with an <see cref="ErrorCodes"/> value: <c>unsupportedVersion</c>
        /// when the envelope's version is not ours, <c>badMessage</c> for anything else.
        /// </summary>
        public static bool TryDecode(string json, out object payload, out string error)
        {
            payload = null;
            error = ErrorCodes.BadMessage;
            if (string.IsNullOrEmpty(json)) return false;

            try
            {
                JObject envelope;
                using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = Settings.MaxDepth, DateParseHandling = DateParseHandling.None })
                {
                    envelope = JToken.ReadFrom(reader) as JObject;
                    if (envelope == null || reader.Read()) return false;   // one object, nothing after it
                }

                if (envelope["v"]?.Type != JTokenType.Integer) return false;
                if (envelope.Value<int>("v") != Version) { error = ErrorCodes.UnsupportedVersion; return false; }

                var name = envelope["t"]?.Type == JTokenType.String ? envelope.Value<string>("t") : null;
                if (name == null || !TypesByName.TryGetValue(name, out var type)) return false;

                var data = envelope["d"];
                if (data == null || data.Type == JTokenType.Null) payload = Activator.CreateInstance(type);
                else if (data.Type == JTokenType.Object) payload = data.ToObject(type, Serializer);
                else return false;

                error = null;
                return payload != null;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is OverflowException
                                      || e is FormatException || e is InvalidCastException)
            {
                // Malformed JSON, or a value of the wrong shape or size for its field
                return false;
            }
        }

        /// <summary>Room settings as JSON, the way the mod saves the host's last settings in its config.</summary>
        public static string EncodeSettings(SettingsDto settings) =>
            JObject.FromObject(settings ?? throw new ArgumentNullException(nameof(settings)), Serializer).ToString(Formatting.None);

        /// <summary>
        /// Reads settings saved by <see cref="EncodeSettings"/>. Null for anything that isn't valid settings (an empty,
        /// hand-edited or outdated save), so the caller falls back to the defaults.
        /// </summary>
        public static SettingsDto DecodeSettings(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                JObject data;
                using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = Settings.MaxDepth, DateParseHandling = DateParseHandling.None })
                {
                    data = JToken.ReadFrom(reader) as JObject;
                    if (data == null || reader.Read()) return null;
                }
                var settings = data.ToObject<SettingsDto>(Serializer);
                return settings != null && settings.ToSettings().IsValid ? settings : null;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is OverflowException
                                      || e is FormatException || e is InvalidCastException)
            {
                return null;
            }
        }
    }
}
