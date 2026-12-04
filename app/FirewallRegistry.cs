using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace ClashGuard
{
    /// <summary>
    /// Reads the local firewall policy store straight from the registry. Used when
    /// the HNetCfg.FwPolicy2 COM API is blocked (some antivirus products do this).
    /// Group Policy overrides live elsewhere and are not merged here.
    /// </summary>
    static class FirewallRegistry
    {
        const string Root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";

        public sealed class Profile
        {
            public string Name;
            public bool Enabled;
            public bool OutboundBlock;
            public bool InboundBlock;
        }

        public sealed class Rule
        {
            public string Name = "";
            public string Group = "";
            public bool Active;
            public bool Allow;
            public bool Outbound;
            public string App = "";
            public string Raw = "";
        }

        public static List<Profile> Profiles()
        {
            var list = new List<Profile>();
            // Registry names: Domain, Standard (= Private), Public.
            string[] keys = { "DomainProfile", "StandardProfile", "PublicProfile" };
            string[] names = { "Domain", "Private", "Public" };
            for (int i = 0; i < keys.Length; i++)
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(Root + "\\" + keys[i]))
                {
                    if (k == null) throw new InvalidOperationException("missing " + keys[i]);
                    list.Add(new Profile
                    {
                        Name = names[i],
                        Enabled = Dword(k, "EnableFirewall", 1) == 1,
                        // In the registry 1 = Block (the COM API uses 0 = Block). Defaults:
                        // outbound Allow, inbound Block.
                        OutboundBlock = Dword(k, "DefaultOutboundAction", 0) == 1,
                        InboundBlock = Dword(k, "DefaultInboundAction", 1) == 1,
                    });
                }
            }
            return list;
        }

        public static List<Rule> Rules()
        {
            var list = new List<Rule>();
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(Root + "\\FirewallRules"))
            {
                if (k == null) return list;
                foreach (string valueName in k.GetValueNames())
                {
                    string raw = k.GetValue(valueName) as string;
                    if (raw == null) continue;
                    var r = new Rule { Raw = raw };
                    // v2.xx|Action=Allow|Active=TRUE|Dir=Out|App=...|Name=...|EmbedCtxt=ClashGuard|
                    foreach (string part in raw.Split('|'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = part.Substring(0, eq);
                        string val = part.Substring(eq + 1);
                        switch (key)
                        {
                            case "Action": r.Allow = val.Equals("Allow", StringComparison.OrdinalIgnoreCase); break;
                            case "Active": r.Active = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                            case "Dir": r.Outbound = val.Equals("Out", StringComparison.OrdinalIgnoreCase); break;
                            case "App": r.App = val; break;
                            case "Name": r.Name = val; break;
                            case "EmbedCtxt": r.Group = val; break;
                        }
                    }
                    list.Add(r);
                }
            }
            return list;
        }

        public static void Read(LocalState s)
        {
            bool allBlock = true;
            var parts = new List<string>();
            foreach (Profile p in Profiles())
            {
                bool block = p.Enabled && p.OutboundBlock;
                if (!block) allBlock = false;
                parts.Add(Chinese(p.Name) + (p.Enabled ? (p.OutboundBlock ? L.T("阻断", "block") : L.T("放行", "allow")) : L.T("防火墙关", "firewall off")));
            }
            s.FirewallBlock = allBlock;
            s.FirewallDetail = string.Join(L.T("，", ", "), parts);
            int guard = 0, other = 0;
            foreach (Rule r in Rules())
            {
                if (r.Group == "ClashGuard") guard++;
                else if (r.Outbound && r.Allow && r.Active && r.Group != "ClashGuardRepair") other++;
            }
            s.GuardRules = guard;
            s.OtherOutboundAllow = other;
        }

        static string Chinese(string profile)
        {
            return profile == "Domain" ? L.T("域", "Domain") : profile == "Private" ? L.T("专用", "Private") : L.T("公用", "Public");
        }

        static int Dword(RegistryKey k, string name, int fallback)
        {
            object v = k.GetValue(name);
            return v is int ? (int)v : fallback;
        }
    }
}
