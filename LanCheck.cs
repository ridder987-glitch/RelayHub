using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;

internal static class LanCheck {
    internal static (bool Local,bool Listening,bool Covered) Inspect(Hub settings){
        if(!IPAddress.TryParse(settings.Lan,out var address))return (false,false,false);
        bool local=!IPAddress.IsLoopback(address)&&NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Any(a=>a.Address.Equals(address));
        bool listening=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(ep=>ep.Port==settings.Listen&&(ep.Address.Equals(IPAddress.Any)||ep.Address.Equals(address)));
        using var leaf=ManagedCertificate.Read();
        bool covered=leaf.MatchesHostname(settings.Lan,allowWildcards:false,allowCommonName:false)&&
            leaf.NotBefore<=DateTime.Now&&DateTime.Now<leaf.NotAfter;
        return (local,listening,covered);
    }
    internal static string Report(Hub settings){
        var (local,listening,covered)=Inspect(settings);
        string Mark(bool ok)=>ok?"OK":"Check";
        string next=!local?"Check the adapter and DHCP reservation. Compare the current address with the one in your game kit.":
            !listening?"Start hosting and confirm your chosen TCP port.":
            !covered?"Check the PC clock and repair the TLS setup for the configured LAN address.":
            "Try the LAN address from a second device on the same network. If it fails, check guest Wi-Fi isolation and the inbound firewall rule.";
        return $"LAN endpoint    {settings.Lan}:{settings.Listen}\n\n"+
            $"{Mark(local)}    Address on an active adapter\n"+
            $"{Mark(listening)}    Matching IPv4 TCP listener\n"+
            $"{Mark(covered)}    Certificate name and dates\n\n{next}\n\n"+
            "Local checks only. This cannot verify router forwarding, the listener’s identity or access from another device.";
    }
}
