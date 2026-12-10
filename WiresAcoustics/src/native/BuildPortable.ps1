param(
 [Parameter(Mandatory=$true)][string]$Zig,
 [Parameter(Mandatory=$true)][string]$SourceDir,
 [Parameter(Mandatory=$true)][string]$OutputDir
)
$ErrorActionPreference='Stop'
$Zig=(Resolve-Path $Zig).Path
$SourceDir=(Resolve-Path $SourceDir).Path
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir=(Resolve-Path $OutputDir).Path
$targets=@(
 @{id='linux-x64';target='x86_64-linux-gnu.2.17';ext='so';x64=$true},
 @{id='mac-x64';target='x86_64-macos.10.15';ext='dylib';x64=$true},
 @{id='mac-arm64';target='aarch64-macos.11.0';ext='dylib';x64=$false}
)
function RunZig([string[]]$Arguments){
 & $Zig @Arguments
 if($LASTEXITCODE -ne 0){throw "zig failed: $Arguments"}
}
foreach($t in $targets){
 $p=Join-Path $OutputDir $t.id
 New-Item -ItemType Directory -Force $p | Out-Null
 $base=@('-target',$t.target,'-std=c++17','-O3','-g0','-ffp-contract=off','-fno-fast-math','-fPIC','-fvisibility=hidden','-pthread')
 $wide=@();if($t.x64){$wide=@('-mavx2','-mfma')}
 $link=if($t.ext -eq 'so'){@('-Wl,-s','-Wl,-soname,WireNativeBinding-linux-x64.so')}else{@('-Wl,-x','-Wl,-install_name,@rpath/WireNativeBinding-macos.dylib')}
 RunZig (@('c++')+$base+@('-c',"$SourceDir\Binding.cpp",'-o',"$p\Binding.o"))
 RunZig (@('c++')+$base+$wide+@('-c',"$SourceDir\FirAvx.cpp",'-o',"$p\Fir.o"))
 RunZig (@('c++')+$base+$link+@('-shared',"$p\Binding.o","$p\Fir.o",'-o',"$p\WireNativeBinding-$($t.id).$($t.ext)"))
}
$x=[IO.File]::ReadAllBytes("$OutputDir\mac-x64\WireNativeBinding-mac-x64.dylib")
$a=[IO.File]::ReadAllBytes("$OutputDir\mac-arm64\WireNativeBinding-mac-arm64.dylib")
if([BitConverter]::ToUInt32($x,0) -ne [uint32]4277009103 -or [BitConverter]::ToUInt32($a,0) -ne [uint32]4277009103){throw 'bad Mach-O slice'}
if([BitConverter]::ToUInt32($x,4) -ne 0x01000007 -or [BitConverter]::ToUInt32($a,4) -ne 0x0100000C){throw 'wrong CPU slice'}
function BE32([uint32]$v){$ar=[BitConverter]::GetBytes($v);[Array]::Reverse($ar);return ,$ar}
$off1=16384
$off2=[int]([Math]::Ceiling(($off1+$x.Length)/16384.0)*16384)
$fat=[byte[]]::new($off2+$a.Length)
$i=0
foreach($v in @([uint32]3405691582,2,[BitConverter]::ToUInt32($x,4),[BitConverter]::ToUInt32($x,8),$off1,$x.Length,14,[BitConverter]::ToUInt32($a,4),[BitConverter]::ToUInt32($a,8),$off2,$a.Length,14)){
 $q=BE32 $v;[Array]::Copy($q,0,$fat,$i,4);$i+=4
}
[Array]::Copy($x,0,$fat,$off1,$x.Length)
[Array]::Copy($a,0,$fat,$off2,$a.Length)
[IO.File]::WriteAllBytes("$OutputDir\WireNativeBinding-macos.dylib",$fat)
Copy-Item "$OutputDir\linux-x64\WireNativeBinding-linux-x64.so" "$OutputDir\WireNativeBinding-linux-x64.so" -Force
Get-FileHash "$OutputDir\WireNativeBinding-linux-x64.so","$OutputDir\WireNativeBinding-macos.dylib" | Format-List Hash,Path

