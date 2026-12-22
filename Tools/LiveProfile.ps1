# Shared compatibility chain for build, export and packaging.
# A numbered release inherits all current features without inventing a new profile.
if($Release){
    if($Release -cnotmatch '^(0|[1-9][0-9]{0,3})(\.(0|[1-9][0-9]{0,3})){2}$'){throw 'Use a numeric major.minor.patch version.'}
    $Aurora=$true
}
$labProfile='Live'
foreach($feature in 'Aurora','Delta','Prism','Surge','Tide','Nova','Studio','Sky','Art','Scenes','Direct'){
    if($labProfile -eq 'Live' -and (Get-Variable -Name $feature -ValueOnly)){$labProfile=$feature}
    Set-Variable -Name $feature -Value ($labProfile -ne 'Live')
}
$mode=if($Release){"App-$Release"}else{$labProfile}
