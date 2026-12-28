$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

function Show-UninstallerMessage([string]$message, [System.Windows.Forms.MessageBoxIcon]$icon) {
    [System.Windows.Forms.MessageBox]::Show($message, 'iPhone Bridge 解除安裝', [System.Windows.Forms.MessageBoxButtons]::OK, $icon) | Out-Null
}

$localData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$expectedDirectory = [System.IO.Path]::GetFullPath((Join-Path $localData 'Programs\iPhone Bridge'))
$installDirectory = [System.IO.Path]::GetFullPath($PSScriptRoot)
if (-not [string]::Equals($installDirectory, $expectedDirectory, [System.StringComparison]::OrdinalIgnoreCase)) {
    Show-UninstallerMessage '安裝路徑不符，已停止移除。' 'Error'
    exit 1
}
if (Get-Process -Name 'IPhoneBridge.Windows' -ErrorAction SilentlyContinue) {
    Show-UninstallerMessage '請先結束傳輸並關閉 iPhone Bridge，再執行解除安裝。' 'Warning'
    exit 2
}

$answer = [System.Windows.Forms.MessageBox]::Show(
    '要解除安裝 iPhone Bridge 嗎？已收到的檔案與個人設定會保留。',
    'iPhone Bridge 解除安裝', 'YesNo', 'Question', 'Button2')
if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { exit 0 }

try {
    # Remove only application-owned files. The user may have saved received files here.
    foreach ($name in 'IPhoneBridge.Windows.exe','LICENSE','THIRD-PARTY-NOTICES.txt') {
        [System.IO.File]::Delete((Join-Path $installDirectory $name))
    }
    $uninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\IPhoneBridge'
    $version = [Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\$uninstallKey", 'DisplayVersion', '')
    if ($version -match '^\d+\.\d+\.\d+$') {
        [System.IO.File]::Delete((Join-Path $installDirectory "phone-bridge-$version.ico"))
    }

    $programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    $shortcuts = Join-Path $programs 'iPhone Bridge'
    [System.IO.File]::Delete((Join-Path $shortcuts 'iPhone Bridge.lnk'))
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($uninstallKey, $false)
    [System.IO.File]::Delete($PSCommandPath)
    foreach ($directory in $shortcuts, $installDirectory) {
        # A non-empty or in-use directory must remain intact.
        try { [System.IO.Directory]::Delete($directory, $false) }
        catch [System.IO.IOException] { }
    }
    Show-UninstallerMessage '已移除 iPhone Bridge。已收到的檔案與個人設定會保留。' 'Information'
}
catch {
    Show-UninstallerMessage ("無法完成解除安裝。" + [Environment]::NewLine + $_.Exception.Message) 'Error'
    exit 1
}
