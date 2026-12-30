#Requires -Version 7.2
# Run with pwsh on Windows, using a JDK (tested with Temurin 25) on PATH.
# All build tools are user-local and hash pinned. No SDK manager or Gradle.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows) { throw 'This build uses Windows user-scoped key protection.' }
$local = Join-Path $env:LOCALAPPDATA 'RelayHub'
$tools = Join-Path $local 'tools'
$keys = Join-Path $local 'signing'
$out = Join-Path $PSScriptRoot 'out'
$work = Join-Path $out ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tools, $work | Out-Null

function Invoke-BuildTool($program, [string[]] $arguments) {
    & $program @arguments
    if ($LASTEXITCODE -ne 0) { throw "$program failed ($LASTEXITCODE)." }
}

function Get-PinnedTool($file, $sha256, $url, [switch] $Base64) {
    $path = Join-Path $tools $file
    if (!(Test-Path -LiteralPath $path)) {
        Write-Host "Fetching $file"
        $client = [Net.Http.HttpClient]::new()
        try {
            $bytes = $client.GetByteArrayAsync($url).GetAwaiter().GetResult()
            if ($Base64) { $bytes = [Convert]::FromBase64String([Text.Encoding]::ASCII.GetString($bytes)) }
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $sha256) {
                throw "Unexpected download checksum for $file"
            }
            [IO.File]::WriteAllBytes($path, $bytes)
        } finally { $client.Dispose() }
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $sha256) { throw "Checksum failed for $path" }
    return $path
}

function Get-SigningPassword {
    # The directory is private at creation. Never silently replace a missing key or password.
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $secret = Join-Path $keys 'password.dpapi'
    $scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
    if (!(Test-Path -LiteralPath $keys)) {
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $acl.SetOwner($user)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $user, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        [IO.FileSystemAclExtensions]::CreateDirectory($acl, $keys) | Out-Null
        $random = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        [IO.File]::WriteAllBytes($secret, [Security.Cryptography.ProtectedData]::Protect($random, $null, $scope))
        $rsa = [Security.Cryptography.RSA]::Create(3072)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                'CN=RelayHub', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $now = [DateTimeOffset]::UtcNow
            $cert = $request.CreateSelfSigned($now.AddDays(-1), $now.AddYears(40))
            try {
                $p12 = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12,
                    [Convert]::ToBase64String($random))
                [IO.File]::WriteAllBytes($keystore, $p12)
            } finally { $cert.Dispose() }
        } finally { $rsa.Dispose() }
    }
    if (!(Test-Path -LiteralPath $keystore) -or !(Test-Path -LiteralPath $secret)) {
        throw "Incomplete signing identity in $keys. Restore the original signing files."
    }
    return [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect(
        [IO.File]::ReadAllBytes($secret), $null, $scope))
}

try {
    $google = 'https://dl.google.com/dl/android/maven2/com/android/tools/build'
    $aaptJar = Get-PinnedTool aapt2.jar 9406AF8E4742DA01E4CE65773E23BDA40ED5F599917B38CACC261C9BA0952331 "$google/aapt2/8.7.3-12006047/aapt2-8.7.3-12006047-windows.jar"
    $sig = Get-PinnedTool apksig.jar C070ED1394629D74641AA0906F60B2FFA1EE77E6366A1F93437F59717B1AEB89 "$google/apksig/8.7.3/apksig-8.7.3.jar"
    $r8 = Get-PinnedTool r8.jar BADBA8E0FD96DC9F41F53A0686F20FC08F1172A9816461FEC13B6635B7C883FA 'https://storage.googleapis.com/r8-releases/raw/8.7.18/r8.jar'
    $android = Get-PinnedTool android.jar EE568219AA3754977207A8FD849FDBF3A299658DD26DD0907D39CA830587F8AA 'https://android.googlesource.com/platform/prebuilts/sdk/+/3af7c93524be6f51e092b87b17f009f13ee98b43/35/public/android.jar?format=TEXT' -Base64

    $aapt = Join-Path $work 'aapt2.exe'
    $zip = [IO.Compression.ZipFile]::OpenRead($aaptJar)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('aapt2.exe'), $aapt) }
    finally { $zip.Dispose() }
    $unsigned = Join-Path $work 'unsigned.apk'
    $signed = Join-Path $work 'signed.apk'
    New-Item -ItemType Directory "$work\classes", "$work\dex", "$work\generated" | Out-Null
    Invoke-BuildTool $aapt @('compile', '--dir', "$PSScriptRoot\res", '-o', "$work\res.zip")
    Invoke-BuildTool $aapt @('link', '-I', $android, '--manifest', "$PSScriptRoot\AndroidManifest.xml",
        '--java', "$work\generated", '-o', $unsigned, "$work\res.zip")
    $sources = Get-ChildItem "$PSScriptRoot\src", "$work\generated" -Filter '*.java' -File -Recurse
    Invoke-BuildTool javac (@('--release','8','-encoding','UTF-8','-Xlint:-options','-proc:none','-classpath',
        $android,'-d',"$work\classes") + $sources.FullName)
    if (!(Test-Path "$work\classes\net\relayhub\admin\MainActivity.class")) { throw 'MainActivity is missing' }
    Invoke-BuildTool jar @('cfM', "$work\app.jar", '-C', "$work\classes", '.')
    Invoke-BuildTool java @('-cp',$r8,'com.android.tools.r8.D8','--release','--min-api','26',
        '--lib',$android,'--output',"$work\dex","$work\app.jar")
    Invoke-BuildTool jar @('ufM', $unsigned, '-C', "$work\dex", '.')

    # Use Google's apksig directly. The short-lived signer receives its password only on stdin.
    $signer = Join-Path $work 'Sign.java'
    @'
import com.android.apksig.ApkSigner;
import com.android.apksig.ApkVerifier;
import java.io.*;
import java.security.*;
import java.security.cert.X509Certificate;
import java.util.*;

class Sign {
    public static void main(String[] args) throws Exception {
        File output = new File(args[2]);
        char[] password = new BufferedReader(new InputStreamReader(System.in, "US-ASCII")).readLine().toCharArray();
        KeyStore store = KeyStore.getInstance("PKCS12");
        try (InputStream input = new FileInputStream(args[0])) { store.load(input, password); }
        String alias = store.aliases().nextElement();
        PrivateKey key = (PrivateKey) store.getKey(alias, password);
        Arrays.fill(password, '\0');
        X509Certificate cert = (X509Certificate) store.getCertificate(alias);
        cert.checkValidity();
        ApkSigner.SignerConfig signer = new ApkSigner.SignerConfig.Builder(
            "RELAY", new com.android.apksig.KeyConfig.Jca(key), List.of(cert)).build();
        new ApkSigner.Builder(List.of(signer)).setInputApk(new File(args[1])).setOutputApk(output)
            .setV1SigningEnabled(false).setV2SigningEnabled(true).setV3SigningEnabled(true)
            .setV4SigningEnabled(false).setAlignmentPreserved(false).setDebuggableApkPermitted(false)
            .build().sign();
        ApkVerifier.Result result = new ApkVerifier.Builder(output).build().verify();
        if (!result.isVerified() || !result.isVerifiedUsingV2Scheme() || !result.isVerifiedUsingV3Scheme()
                || !result.getSignerCertificates().equals(List.of(cert)))
            throw new GeneralSecurityException("APK signature verification failed " + result.getErrors());
        System.out.println("Verified APK signatures v2 and v3. Signing certificate SHA-256 "
            + HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(cert.getEncoded())));
    }
}
'@ | Set-Content -LiteralPath $signer -Encoding utf8NoBOM
    $keystore = Join-Path $keys 'release.p12'
    Get-SigningPassword | & java -cp $sig $signer $keystore $unsigned $signed
    if ($LASTEXITCODE -ne 0) { throw 'Signing or verification failed.' }
    $target = Join-Path $out 'RelayHub.apk'
    [IO.File]::Move($signed, $target, $true)
    Write-Host "Built $target"
    Write-Host "APK SHA-256 $((Get-FileHash -LiteralPath $target).Hash)"
} finally {
    if ((Split-Path $work -Parent) -eq $out -and (Split-Path $work -Leaf) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
