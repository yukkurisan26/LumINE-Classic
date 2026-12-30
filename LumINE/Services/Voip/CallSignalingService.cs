using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using LumINE.Services.Vyline;
using LumINE.Utils;

namespace LumINE.Services.Voip
{
    public sealed class LineCallRoute
    {
        public string FromToken { get; set; }
        public string VoipAddress { get; set; }
        public int VoipUdpPort { get; set; }
        public int VoipTcpPort { get; set; }
        public string FromZone { get; set; }
        public string ToZone { get; set; }
        public bool FakeCall { get; set; }
        public string ToMid { get; set; }
        public string CommParam { get; set; }
        public string Stid { get; set; }
        public string VoipAddress6 { get; set; }
        public string Stnpk { get; set; }
        public string MpKeyBase64 { get; set; }

        public bool IsPlanet
        {
            get { return !string.IsNullOrEmpty(MpKeyBase64); }
        }

        public string PrimaryHost
        {
            get
            {
                if (string.IsNullOrEmpty(VoipAddress)) return "";
                int comma = VoipAddress.IndexOf(',');
                return comma >= 0 ? VoipAddress.Substring(0, comma).Trim() : VoipAddress.Trim();
            }
        }
    }

    /// <summary>
    /// LINE CallService (/V4, Thrift Compact protocol) ported from vyline-dev/vyline (MIT License).
    /// </summary>
    public sealed class CallSignalingService
    {
        public const string RequestPath = "/V4";
        public const int CallTypeAudio = 1;

        private readonly RequestClient _request;

        public CallSignalingService(RequestClient request)
        {
            _request = request;
        }

        public static string DefaultDevName()
        {
            return DesktopIdentity.IsIpad ? "iPad" : "Windows";
        }

        public static PlanetUserAgent BuildPlanetUserAgent()
        {
            if (DesktopIdentity.IsIpad)
            {
                return new PlanetUserAgent
                {
                    OsName = "iOS",
                    OsVersion = DesktopIdentity.SystemVersion,
                    DeviceName = "iPad",
                    AppVersion = DesktopIdentity.AppVersion,
                    EngineVersion = DesktopIdentity.AppVersion,
                    AppReleaseInfo = DesktopIdentity.ApplicationHeader,
                    Manufacturer = "Apple"
                };
            }
            return new PlanetUserAgent
            {
                OsName = "Windows",
                OsVersion = DesktopIdentity.SystemVersion,
                DeviceName = "Windows PC",
                AppVersion = DesktopIdentity.AppVersion,
                EngineVersion = DesktopIdentity.AppVersion,
                AppReleaseInfo = DesktopIdentity.ApplicationHeader,
                Manufacturer = "Microsoft"
            };
        }

        public async Task<LineCallRoute> AcquireCallRouteAsync(string toMid, int callType = CallTypeAudio, CancellationToken ct = default(CancellationToken))
        {
            var envMap = new Dictionary<object, object>
            {
                { "devname", DefaultDevName() }
            };
            var args = new List<ThriftField>
            {
                new ThriftField(ThriftTypes.String, 2, toMid),
                new ThriftField(ThriftTypes.I32, 3, callType),
                new ThriftField(ThriftTypes.Map, 4, new ThriftMapValue(ThriftTypes.String, ThriftTypes.String, envMap))
            };
            var result = await _request.RequestCoreAsync(RequestPath, args, "acquireCallRoute", null, false, 15000, ct).ConfigureAwait(false);
            var fields = result.Success as Dictionary<int, object>;
            if (fields == null)
                throw new InvalidOperationException("acquireCallRoute returned empty response.");

            var route = new LineCallRoute
            {
                FromToken = GetStr(fields, 1),
                VoipAddress = GetStr(fields, 3),
                VoipUdpPort = GetInt(fields, 4),
                VoipTcpPort = GetInt(fields, 5),
                FromZone = GetStr(fields, 6),
                ToZone = GetStr(fields, 7),
                FakeCall = GetBool(fields, 8),
                ToMid = GetStr(fields, 10),
                CommParam = GetStr(fields, 12),
                Stid = GetStr(fields, 13),
                VoipAddress6 = GetStr(fields, 17),
                Stnpk = GetStr(fields, 20)
            };

            if (!string.IsNullOrEmpty(route.CommParam))
            {
                try
                {
                    var obj = JsonObject.Parse(route.CommParam);
                    if (obj.ContainsKey("mpkey") && obj["mpkey"].ValueType == JsonValueType.String)
                        route.MpKeyBase64 = obj.GetNamedString("mpkey");
                }
                catch { }
            }
            return route;
        }

        private static string GetStr(Dictionary<int, object> d, int id)
        {
            object v;
            return d.TryGetValue(id, out v) && v != null ? v.ToString() : null;
        }

        private static int GetInt(Dictionary<int, object> d, int id)
        {
            object v;
            int n;
            return d.TryGetValue(id, out v) && v != null && int.TryParse(v.ToString(), out n) ? n : 0;
        }

        private static bool GetBool(Dictionary<int, object> d, int id)
        {
            object v;
            if (!d.TryGetValue(id, out v) || v == null) return false;
            if (v is bool b) return b;
            bool parsed;
            return bool.TryParse(v.ToString(), out parsed) && parsed;
        }
    }
}
