#requires -Version 5.1
param([ValidateSet('Status','Launch','Rollback','Activate','Verify','Menu')][string]$Action='Status')
$ErrorActionPreference='Stop'
. "$PSScriptRoot/ReleaseState.ps1"
function Show-Release($State){
    $app=Get-AppFolder $State.current
    Write-Host ''
    Write-Host "  ModLab    $($State.current)" -ForegroundColor Cyan
    if($State.current -ne 'Aurora'){
        $info=Get-Content -LiteralPath "$app/release.json" -Raw -Encoding UTF8|ConvertFrom-Json
        Write-Host "  $($info.notes)"
        Write-Host "  Game $($info.game.Substring(0,8))"
    }
    if($State.pending){Write-Host "  Ready on next launch    $($State.pending)" -ForegroundColor Yellow}
    if($State.previous){Write-Host "  Previous selection      $($State.previous)"}
    Write-Host ''
    Write-Host '  Local app'
    Write-Host "  $app\Local\ModLabManager.exe"
    Write-Host '  Matching client ZIP for private testing'
    Write-Host "  $(Get-ClientZip $State.current)"
    Write-Host ''
}
function Start-SelectedApp {
    $state=Read-ReleaseState
    if($state.pending){
        Write-Host "Checking the update to $($state.pending)..."
        try{Switch-ModLab}
        catch{Write-Warning "Continuing with the installed app. $($_.Exception.Message)"}
        $state=Read-ReleaseState
    }
    Confirm-App $state.current
    if(Get-Process -Name ModLabManager -ErrorAction SilentlyContinue){throw 'ModLab is already open.'}
    $app=Get-AppFolder $state.current
    Write-Host "Starting ModLab $($state.current)"
    Start-Process -FilePath "$app\Local\ModLabManager.exe" -WorkingDirectory "$app\Local"
}
function Test-SelectedApp {
    $state=Read-ReleaseState
    Confirm-App $state.current -Full
    if($state.pending){Confirm-App $state.pending -Full}
    Write-Host 'Release files and client ZIP verified.' -ForegroundColor Green
}
switch($Action){
    'Launch' {Start-SelectedApp}
    'Status' {Show-Release (Read-ReleaseState)}
    'Verify' {Test-SelectedApp}
    'Activate' {Switch-ModLab}
    'Rollback' {Switch-ModLab -Rollback}
    'Menu' {
        while($true){
            $state=Read-ReleaseState
            Show-Release $state
            Write-Host '  [1] Start ModLab                [2] Verify files'
            if($state.pending){Write-Host "  [3] Finish update to $($state.pending)"}
            elseif($state.previous){Write-Host "  [3] Switch back to $($state.previous)"}
            Write-Host '  [4] Select client ZIP           [Q] Close'
            if($state.pending){Write-Host "  [5] Skip this update and keep $($state.current)"}
            Write-Host ''
            Write-Host '  Switching requires a closed game and server. Let active jobs finish.'
            Write-Host '  Installed mods and History stay on this PC.'
            $answer=Read-Host '  Select'
            try{
                switch($answer){
                    '1' {Start-SelectedApp;return}
                    '2' {Test-SelectedApp}
                    '3' {if($state.pending){Switch-ModLab}else{Switch-ModLab -Rollback}}
                    '4' {
                        $zip=Get-ClientZip $state.current
                        if(!(Test-Path -LiteralPath $zip)){throw 'Archive unavailable.'}
                        Start-Process -FilePath "$env:WINDIR\explorer.exe" -ArgumentList ('/select,"'+$zip+'"')
                    }
                    '5' {if($state.pending){Switch-ModLab -KeepCurrent}}
                    'Q' {return}
                }
            }catch{Write-Host $_.Exception.Message -ForegroundColor Yellow}
        }
    }
}
