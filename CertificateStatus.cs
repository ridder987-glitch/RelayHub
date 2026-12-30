internal static class CertificateStatus {
    internal static string Describe(){
        try{using var cert=ManagedCertificate.Read();double days=(cert.NotAfter.ToUniversalTime()-DateTime.UtcNow).TotalDays;return days<=0?"TLS expired":$"TLS expires in {Math.Ceiling(days)} days";}
        catch{return "TLS setup required";}
    }
}
