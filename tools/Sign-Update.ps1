# Windows PowerShell 5.1. The signing key stays in the publisher's Windows key store.
param([switch]$Initialize, [string]$Out, [string]$Exe, [string]$Assets,
      [int]$Revision, [string]$Minimum='1.9.6', [string]$ExeNotes, [string]$SyncNotes)
$ErrorActionPreference='Stop'
$provider=[System.Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider
$name='MintDock.Updates.JMToo.v1'
if(![System.Security.Cryptography.CngKey]::Exists($name,$provider)){
  if(!$Initialize){ throw 'No signing key on this Windows account. Do not silently rotate it.' }
  $p=New-Object System.Security.Cryptography.CngKeyCreationParameters
  $p.Provider=$provider
  $p.ExportPolicy=[System.Security.Cryptography.CngExportPolicies]::None
  $p.KeyUsage=[System.Security.Cryptography.CngKeyUsages]::Signing
  $p.Parameters.Add([System.Security.Cryptography.CngProperty]::new('Length',[BitConverter]::GetBytes([int]3072),0))
  $key=[System.Security.Cryptography.CngKey]::Create([System.Security.Cryptography.CngAlgorithm]::Rsa,$name,$p)
} else {
  $key=[System.Security.Cryptography.CngKey]::Open($name,$provider)
}
$rsa=[System.Security.Cryptography.RSACng]::new($key)
try {
  $pub=[Convert]::ToBase64String($rsa.ExportParameters($false).Modulus)
  if($Initialize){ Write-Output $pub; return }
  if(!(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../src/SignedFeed.cs')).Contains('"'+$pub+'"')){throw 'Wrong public key'}
  if(!$Exe -or !$Assets -or !$Out -or $Revision -lt 196 -or !$ExeNotes -or !$SyncNotes){throw 'Missing release input'}
  $info=[Reflection.AssemblyName]::GetAssemblyName((Resolve-Path -LiteralPath $Exe).Path)
  if($info.Name -cne 'PokeCatchLauncher' -or $info.Version.Revision -ne 0){throw 'Wrong executable'}
  $v=$info.Version.ToString(3)
  if([version]$Minimum -gt $info.Version -or $Minimum -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid minimum'}
  $utf8=[Text.UTF8Encoding]::new($false,$true)
  $normal=[IO.File]::ReadAllText((Resolve-Path -LiteralPath (Join-Path $Assets 'DockBookmark.txt')).Path,$utf8)
  $card=[IO.File]::ReadAllText((Resolve-Path -LiteralPath (Join-Path $Assets 'DockBookmark.card.txt')).Path,$utf8)
  foreach($url in @($normal,$card)){
    if(!$url.StartsWith('javascript:') -or !$url.Contains('DOCKTAG') -or $url.Length -gt 32767){throw 'Bad bookmark'}
  }
  $dest=(New-Item -ItemType Directory -Force -Path $Out).FullName
  $sync=Join-Path $dest 'bookmarks.json'
  [IO.File]::WriteAllText($sync,([ordered]@{normal=$normal;card=$card}|ConvertTo-Json -Compress),$utf8)
  $app=Join-Path $dest 'MintDock.exe'
  Copy-Item -LiteralPath $Exe -Destination $app -Force
  $lines=@('MintDock/JMToo/1',$v,$Revision.ToString(),$Minimum,
           (Get-Item -LiteralPath $app).Length.ToString(),(Get-FileHash -LiteralPath $app).Hash,
           (Get-Item -LiteralPath $sync).Length.ToString(),(Get-FileHash -LiteralPath $sync).Hash,
           [Convert]::ToBase64String($utf8.GetBytes($ExeNotes)),[Convert]::ToBase64String($utf8.GetBytes($SyncNotes)))
  $body=($lines -join "`n")+"`n"
  $sig=$rsa.SignData($utf8.GetBytes($body),[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
  [IO.File]::WriteAllText((Join-Path $dest 'update.txt'),$body+[Convert]::ToBase64String($sig),$utf8)
  Write-Output "Signed MintDock $v / sync $Revision"
} finally { $rsa.Dispose(); $key.Dispose() }
