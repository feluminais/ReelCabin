#Requires -Version 7.6

<#
.SYNOPSIS
    Builds the signed release APKs of the Android app under a new version, commits that version and tags it.

.DESCRIPTION
    Refuses to run when the working tree has uncommitted changes, so the APKs always match a commit, and when the tag
    for the next version already exists, or when the smoke test in step 3 lacks a tool it needs. Then, with the
    priority, caps and one-run-at-a-time lock of scripts/Test.ps1 (HeavyJob.psm1) for steps 1 to 3:

    1. Runs qualityCheck (detekt, Android lint, the unit tests).
    2. Raises versionCode by one and the patch of versionName by one in android/app/version.properties.
    3. Runs :app:assembleRelease, then scripts/Test-SmokeAndroid.ps1 on the arm64-v8a APK it built: on a throwaway
       emulator the app connects to a test sharing server, plays a film and downloads it (about 3 minutes, needs the
       emulator and the system image that script names). When the build or the smoke test fails, the old numbers go
       back and nothing is committed.
    4. Copies the arm64-v8a APK to reelcabin-<version>.apk and the armeabi-v7a one to
       reelcabin-<version>-armeabi-v7a.apk at the repository root, which git ignores.
    5. Commits the new numbers as "chore(release): android <version> (versionCode <n>)".
    6. Tags that commit android-v<version> (annotated). The Android app has its own version and its own GitHub
       releases, apart from the desktop app's.

    It pushes nothing and makes no GitHub release: it ends by naming the two files and the tag to publish.

    Signing needs RELEASE_KEYSTORE_PATH, RELEASE_STORE_PASSWORD, RELEASE_KEY_ALIAS and RELEASE_KEY_PASSWORD, in
    android/local.properties or as environment variables of the same names. Without them assembleRelease fails.
    When neither holds the passwords, the script takes the keystore password saved with -SavePassword from Windows
    Credential Manager and uses it for both: a PKCS12 keystore has one password for the store and the key.

.PARAMETER SavePassword
    Asks for the keystore password, checks that it opens the keystore, and saves it in Windows Credential Manager
    under "ReelCabin Android release keystore". Builds nothing. Run it once in a terminal, and again after changing
    the password.
#>
param([switch]$SavePassword)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$android = Join-Path $root 'android'
$versionFile = Join-Path $android 'app/version.properties'
$apks = Join-Path $android 'app/build/outputs/apk/release'
$smokeTest = Join-Path $PSScriptRoot 'Test-SmokeAndroid.ps1'
$utf8 = New-Object System.Text.UTF8Encoding $false
Import-Module (Join-Path $PSScriptRoot 'HeavyJob.psm1')

$credentialTarget = 'ReelCabin Android release keystore'

# Generic credentials in Windows Credential Manager, through advapi32: PowerShell has no cmdlet that reads one back.
function Initialize-CredentialStore {
    if ('ReelCabinCredentials' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class ReelCabinCredentials
{
    private const int Generic = 1;
    private const int PersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public static string Read(string target)
    {
        IntPtr buffer;
        if (!CredRead(target, Generic, 0, out buffer)) return null;
        try
        {
            var credential = (Credential)Marshal.PtrToStructure(buffer, typeof(Credential));
            return Marshal.PtrToStringUni(credential.CredentialBlob, credential.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(buffer);
        }
    }

    public static void Write(string target, string userName, string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var credential = new Credential
        {
            Type = Generic,
            TargetName = target,
            UserName = userName,
            Persist = PersistLocalMachine,
            CredentialBlobSize = bytes.Length,
            CredentialBlob = Marshal.AllocHGlobal(bytes.Length),
        };
        try
        {
            Marshal.Copy(bytes, 0, credential.CredentialBlob, bytes.Length);
            if (!CredWrite(ref credential, 0)) throw new Win32Exception();
        }
        finally
        {
            Marshal.FreeHGlobal(credential.CredentialBlob);
        }
    }
}
'@
}

# RELEASE_KEYSTORE_PATH as Gradle reads it: the environment first, then local.properties, relative to android/.
function Get-KeystorePath {
    $path = $env:RELEASE_KEYSTORE_PATH
    if (-not $path) {
        $properties = Join-Path $android 'local.properties'
        if (Test-Path -LiteralPath $properties) {
            $line = Select-String -LiteralPath $properties -Pattern '^\s*RELEASE_KEYSTORE_PATH\s*[=:]\s*(.+?)\s*$' | Select-Object -First 1
            if ($line) { $path = $line.Matches[0].Groups[1].Value }
        }
    }
    if (-not $path) { throw 'RELEASE_KEYSTORE_PATH is set neither in android/local.properties nor in the environment.' }
    if (-not [System.IO.Path]::IsPathRooted($path)) { $path = Join-Path $android $path }
    $path
}

# Gradle in android/ with the caps of scripts/Test.ps1. The caller holds the run lock.
function Invoke-GradleTask([string]$Task) {
    Push-Location -LiteralPath $android
    try {
        $result = Invoke-Gradle (@('--console=plain') + (Get-GradleCaps) + $Task)
    }
    finally {
        Pop-Location
    }
    if ($result.Code -ne 0) { throw "Gradle failed: $Task" }
}

# Only assembleRelease reads the passwords, so they leave the environment before the smoke test starts.
function Clear-FilledPassword {
    foreach ($name in $script:filled) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
    $script:filled = @()
}

# The text of version.properties with both numbers raised, and the new numbers.
function Step-Version([string]$Text) {
    $code = [regex]::Match($Text, '(?m)^versionCode=(\d+)\r?$')
    $name = [regex]::Match($Text, '(?m)^versionName=(\d+)\.(\d+)\.(\d+)\r?$')
    if (-not $code.Success -or -not $name.Success) {
        throw "android/app/version.properties needs a versionCode=<n> line and a versionName=<major>.<minor>.<patch> line."
    }
    $newCode = [int]$code.Groups[1].Value + 1
    $newName = '{0}.{1}.{2}' -f $name.Groups[1].Value, $name.Groups[2].Value, ([int]$name.Groups[3].Value + 1)
    $raised = [regex]::Replace($Text, '(?m)^versionCode=\d+(?=\r?$)', "versionCode=$newCode")
    $raised = [regex]::Replace($raised, '(?m)^versionName=[\d.]+(?=\r?$)', "versionName=$newName")
    [pscustomobject]@{ Text = $raised; Code = $newCode; Name = $newName }
}

if ($SavePassword) {
    $keystore = Get-KeystorePath
    $password = Read-Host -MaskInput "Password of $keystore"
    try {
        $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            $keystore, $password, [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
        $certificate.Dispose()
    }
    catch {
        throw "That password does not open $keystore. Nothing was saved."
    }
    Initialize-CredentialStore
    [ReelCabinCredentials]::Write($credentialTarget, 'reelcabin', $password)
    Write-Host "Saved in Windows Credential Manager as '$credentialTarget'."
    return
}

# Filled from Credential Manager for this run only, and cleared at the end.
$filled = @()
if ($IsWindows -and -not $env:RELEASE_STORE_PASSWORD -and -not $env:RELEASE_KEY_PASSWORD -and
    -not (Select-String -LiteralPath (Join-Path $android 'local.properties') -Pattern '^\s*RELEASE_(STORE|KEY)_PASSWORD\s*[=:]' -Quiet -ErrorAction SilentlyContinue)) {
    Initialize-CredentialStore
    $saved = [ReelCabinCredentials]::Read($credentialTarget)
    if ($saved) {
        $env:RELEASE_STORE_PASSWORD = $saved
        $env:RELEASE_KEY_PASSWORD = $saved
        $filled = 'RELEASE_STORE_PASSWORD', 'RELEASE_KEY_PASSWORD'
    }
}

Push-Location -LiteralPath $root
try {

$dirty = git status --porcelain --untracked-files=all
if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
if ($dirty) { throw "The working tree has uncommitted changes. Commit or stash them first:`n$($dirty -join "`n")" }

$old = [System.IO.File]::ReadAllText($versionFile)
$new = Step-Version $old
$tag = "android-v$($new.Name)"
git rev-parse --quiet --verify "refs/tags/$tag" | Out-Null
if ($LASTEXITCODE -eq 0) { throw "The tag $tag already exists. Raise the version in android/app/version.properties past it first." }
# A missing emulator or system image would otherwise show only after the whole build.
& $smokeTest -CheckOnly

# The lock covers the CPU-heavy steps only. Copying, committing and tagging below take moments and wait for nothing.
try {
    # Inside the try, so a wait stopped with Ctrl+C still reaches Exit-HeavyJob.
    Enter-HeavyJob "scripts/release-android.ps1 in $root"
    Invoke-GradleTask 'qualityCheck'

    [System.IO.File]::WriteAllText($versionFile, $new.Text, $utf8)
    Write-Host "Building $($new.Name) (versionCode $($new.Code))"

    $built = $false
    try {
        # An APK left from an earlier build must not be copied under the new name.
        if (Test-Path -LiteralPath $apks) { Remove-Item -LiteralPath $apks -Recurse -Force }
        try {
            Invoke-GradleTask ':app:assembleRelease'
        }
        finally {
            Clear-FilledPassword
        }
        # The arm64 APK that ships, on a throwaway emulator against a test sharing server. A failure here takes the
        # same way out as a failed build: the old numbers go back and nothing is copied, committed or tagged. The
        # smoke test runs in this process, so it holds this run's lock instead of waiting for it.
        & $smokeTest -Apk (Join-Path $apks 'app-arm64-v8a-release.apk')
        $built = $true
    }
    finally {
        # Also when the build is stopped with Ctrl+C: no APK with the new numbers left the build folder, which the next
        # run empties, so they are free to use again.
        if (-not $built) {
            [System.IO.File]::WriteAllText($versionFile, $old, $utf8)
            Write-Host "Put back the old version in android/app/version.properties."
        }
    }
}
finally {
    Exit-HeavyJob
}

$kept = "android/app/version.properties is left at $($new.Name) (versionCode $($new.Code)), which the built APKs carry. Commit it, or revert it and delete those APKs."
$copies = @(
    @{ From = 'app-arm64-v8a-release.apk'; To = "reelcabin-$($new.Name).apk" },
    @{ From = 'app-armeabi-v7a-release.apk'; To = "reelcabin-$($new.Name)-armeabi-v7a.apk" }
)
$written = foreach ($copy in $copies) {
    $from = Join-Path $apks $copy.From
    $to = Join-Path $root $copy.To
    try {
        if (-not (Test-Path -LiteralPath $from)) { throw "The build wrote no $($copy.From)." }
        Copy-Item -LiteralPath $from -Destination $to -Force
    }
    catch {
        throw "Copying $($copy.From) failed: $($_.Exception.Message) $kept"
    }
    $to
}

git commit -m "chore(release): android $($new.Name) (versionCode $($new.Code))" -- $versionFile
if ($LASTEXITCODE -ne 0) { throw "git commit failed. $kept" }
git tag -a $tag -m "Android $($new.Name) (versionCode $($new.Code))"
if ($LASTEXITCODE -ne 0) { throw "Tagging $tag failed. The version is committed; tag that commit by hand." }

Write-Host ''
Write-Host "To publish, push the commit and the tag $tag, and attach these files to a GitHub release on that tag:"
foreach ($file in $written) {
    $megabytes = [math]::Round((Get-Item -LiteralPath $file).Length / 1MB, 1)
    Write-Host "  $file ($megabytes MB)"
}

}
finally {
    Clear-FilledPassword
    Pop-Location
}
