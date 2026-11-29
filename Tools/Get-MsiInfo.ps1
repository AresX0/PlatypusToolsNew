param([Parameter(Mandatory)] [string]$Path)

function Get-MsiProp {
    param([string]$MsiPath, [string]$Property)
    try {
        $wi = New-Object -ComObject WindowsInstaller.Installer
        $db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, @($MsiPath, 0))
        $query = "SELECT Value FROM Property WHERE Property='$Property'"
        $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @($query))
        $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
        $rec = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if ($rec) {
            return $rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, @(1))
        }
    }
    catch {
        return "ERR $($_.Exception.Message)"
    }
    return ""
}

foreach ($p in 'ProductName', 'ProductCode', 'ProductVersion', 'UpgradeCode', 'Manufacturer') {
    "{0,-15}: {1}" -f $p, (Get-MsiProp -MsiPath $Path -Property $p)
}
