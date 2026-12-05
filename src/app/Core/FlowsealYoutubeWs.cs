using System;
using System.IO;
using System.Linq;

namespace Obhod.Core;

/// <summary>Expand the options supplied by Flowseal 2.0's service.bat without running CMD or installing a service.</summary>
internal static class FlowsealYoutubeWs
{
    internal static string Expand(string args, string root)
    {
        if (!args.Contains("%YoutubeWS", StringComparison.OrdinalIgnoreCase)) return args;
        var mode = "ws-disorder";
        var file = Path.Combine(root, "utils", "youtube_ws.enabled");
        if (File.Exists(file))
            mode = File.ReadLines(file).FirstOrDefault(l => l.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))?[5..].Trim() ?? "disabled";

        var action = mode.ToLowerInvariant() switch
        {
            "ws-fake" => "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
            "ws-disorder" => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
            "ws-disorder2" => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
            _ => "",
        };

        string opts = "", profile = "";
        if (action.Length > 0)
        {
            var lua = Path.Combine(root, "lua");
            opts = $@"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@""{Path.Combine(lua, "wssize-compensate.lua")}"" --lua-init=@""{Path.Combine(lua, "wssize-retry.lua")}""";
            if (mode.Equals("ws-fake", StringComparison.OrdinalIgnoreCase)) opts += " --blob=gz:0x00000000";
            profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello " + action + " --new";
        }
        return args.Replace("%YoutubeWSOptions%", opts, StringComparison.OrdinalIgnoreCase)
                   .Replace("%YoutubeWSProfile%", profile, StringComparison.OrdinalIgnoreCase);
    }
}
