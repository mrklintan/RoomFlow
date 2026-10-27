"""Compile/pure-test/inspect only. Never launch either product executable or activate MF."""
from pathlib import Path
import argparse,datetime,hashlib,json,os,shutil,struct,subprocess,tomllib

parser=argparse.ArgumentParser();parser.add_argument('--toolchain-receipt',required=True);args=parser.parse_args()
here=Path(__file__).resolve().parent;repo=here.parent.parent
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def git(*args):return subprocess.check_output(['git','-C',str(repo),*args]).decode().strip()
source=git('rev-parse','HEAD')
assert len(source)==40 and not git('status','--porcelain'),'Exact clean source required'
payload=repo/'artifacts/run/offline-mf'/source/'win-x64'
assert not payload.exists(),'Existing source-bound candidate is immutable'
stamp=datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%S%fZ')
evidence=repo/'artifacts'/('offline-mf-build-'+stamp);evidence.mkdir(parents=True)
receipt_path=Path(args.toolchain_receipt).resolve();tool=read(receipt_path)
assert tool['rust']=='1.99.1' and tool['target']=='x86_64-pc-windows-msvc'
for n in ['cargo','rustc']:assert sha(Path(tool[n]))==tool[n+'Sha256'],'Toolchain bytes changed'
env=os.environ.copy()
setup=subprocess.check_output(f'cmd.exe /d /s /c ""{tool["vsDevCmd"]}" -no_logo -arch=x64 -host_arch=x64 >nul && set"')
for line in setup.decode(errors='replace').splitlines():
    if '=' in line and not line.startswith('='):
        k,v=line.split('=',1);env[k]=v
env.update(CARGO_HOME=tool['cargoHome'],RUSTUP_HOME=tool['rustupHome'],RUSTC=tool['rustc'],CARGO_TARGET_DIR=str(evidence/'rust-target'),ROOMFLOW_SOURCE_SHA=source,RUSTFLAGS='-C target-feature=+crt-static')
env['PATH']=str(Path(tool['cargo']).parent)+';'+env.get('Path',env.get('PATH',''))
commands=[]
def run(label,command,cwd=repo):
    with (evidence/(label+'.log')).open('wb') as log:p=subprocess.run(command,cwd=cwd,env=env,stdout=log,stderr=subprocess.STDOUT)
    commands.append({'command':command,'workingDirectory':str(cwd),'exitCode':p.returncode})
    (evidence/'commands.json').write_text(json.dumps(commands,indent=2)+'\n')
    print((evidence/(label+'.log')).read_text(errors='replace')[-3500:],flush=True)
    if p.returncode:raise RuntimeError(f'{label} failed ({p.returncode}); no candidate pass')

parent_lock=repo/'tools/engine-evaluation/mf-c01/OpenAir-mf.Cargo.lock'
approved={(p['name'],p['version'],p.get('source'),p.get('checksum')) for p in tomllib.loads(parent_lock.read_text(encoding='utf-8-sig'))['package'] if p.get('source')}
lock=here/'rust/Cargo.lock';packages=tomllib.loads(lock.read_text())['package']
assert all((p['name'],p['version'],p.get('source'),p.get('checksum')) in approved for p in packages if p.get('source')),'Registry pin drift'
assert not any('fdk' in p['name'].lower() for p in packages),'FDK substitute forbidden'
lock_before=sha(lock)
run('compiler',[tool['rustc'],'-vV'])
run('rust-build',[tool['cargo'],'build','--locked','--release','--target','x86_64-pc-windows-msvc','--bin','roomflow-offline-mf'],here/'rust')
run('rust-pure-tests',[tool['cargo'],'test','--locked','--release','--target','x86_64-pc-windows-msvc','--lib'],here/'rust')
run('rust-tree',[tool['cargo'],'tree','--locked','--target','x86_64-pc-windows-msvc','--edges','normal,build'],here/'rust')
assert sha(lock)==lock_before and 'fdk' not in (evidence/'rust-tree.log').read_text().lower()
run('supervisor-publish',['dotnet','publish',str(here/'RoomFlow.OfflineMf/RoomFlow.OfflineMf.csproj'),'-c','Release','-r','win-x64','--self-contained','true','--no-restore','--output',str(payload)])
helper=payload/'roomflow-offline-mf.exe';shutil.copyfile(evidence/'rust-target/x86_64-pc-windows-msvc/release/roomflow-offline-mf.exe',helper)

# Static PE/import inspection proves the actual native path survived linking, without executing it.
image=helper.read_bytes();pe=struct.unpack_from('<I',image,60)[0]
assert image[pe:pe+4]==b'PE\0\0' and struct.unpack_from('<H',image,pe+4)[0]==0x8664
assert struct.unpack_from('<H',image,pe+24)[0]==0x20b and struct.unpack_from('<H',image,pe+92)[0]==3
section_count=struct.unpack_from('<H',image,pe+6)[0];optional_size=struct.unpack_from('<H',image,pe+20)[0]
sections=pe+24+optional_size
def offset(rva):
    for i in range(section_count):
        start=sections+i*40;size,base,raw_bytes,raw=struct.unpack_from('<IIII',image,start+8)
        if base<=rva<base+max(size,raw_bytes):return raw+rva-base
    raise ValueError('Unmapped PE RVA')
def string(at):return image[at:image.index(0,at)].decode('ascii')
imports={};at=offset(struct.unpack_from('<I',image,pe+24+120)[0])
while any(image[at:at+20]):
    thunk,_,_,name,first=struct.unpack_from('<IIIII',image,at);lib=string(offset(name)).lower();symbols=[];t=offset(thunk or first)
    while True:
        entry=struct.unpack_from('<Q',image,t)[0];t+=8
        if not entry:break
        if not entry>>63:symbols.append(string(offset(entry)+2))
    imports[lib]=symbols;at+=20
symbols={s for group in imports.values() for s in group}
assert {'MFStartup','MFShutdown','CoInitializeEx','CoCreateInstance'}<=symbols,'MF/COM code was not linked'
assert bytes.fromhex('510CAF937522D245A35BF2BA21CAED00') in image,'AAC encoder CLSID absent'
assert bytes.fromhex('A786D1328F21754C8876DD77273A8999') in image,'AAC decoder CLSID absent'
assert source.encode() in image,'Compiled helper source identity absent'
(evidence/'helper-pe-imports.json').write_text(json.dumps({'machine':'x64','subsystem':3,'imports':imports,'encoderAndDecoderClsidsPresent':True,'helperExecuted':False},indent=2)+'\n')
licenses=payload/'licenses';licenses.mkdir()
for name in ['LICENSE','NOTICE.md','UPSTREAM-PROVENANCE.json','LOCK-PROVENANCE.json','Cargo.lock']:
    shutil.copyfile(here/'rust'/name,licenses/name)
files=[{'Path':p.relative_to(payload).as_posix(),'Bytes':p.stat().st_size,'Sha256':sha(p)} for p in sorted(payload.rglob('*')) if p.is_file()]
assert len(files)<=512 and sum(f['Bytes'] for f in files)<=512*1024*1024
manifest={'Version':1,'Source':source,'Workspace':str(repo),'WindowsBuild':'Microsoft Windows NT 10.0.26200.0','Helper':helper.name,'Supervisor':'RoomFlow.OfflineMf.exe','LaunchProfile':'DetachedConsoleHelper.v1','CreationFlags':0x8040C,'WireFrameBytes':65536,'Frames':8,'Files':files}
assert os.sys.getwindowsversion().build==26200,'Package build differs from scoped Windows build'
manifest_path=payload/'offline-mf-manifest.json';manifest_path.write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
assert git('rev-parse','HEAD')==source and not git('status','--porcelain'),'Source moved during build'
result={'source':source,'sourceClean':True,'manifest':str(manifest_path),'manifestSha256':sha(manifest_path),'helperSha256':sha(helper),'supervisorSha256':sha(payload/'RoomFlow.OfflineMf.exe'),'airPlaySha256':sha(payload/'RoomFlow.AirPlay.dll'),'payload':str(payload),'files':len(files),'bytes':sum(f['Bytes'] for f in files),'evidence':str(evidence),'toolchainReceipt':str(receipt_path),'toolchainReceiptSha256':sha(receipt_path),'cargoLockSha256':lock_before,'registryPinsChanged':False,'rustFlags':env['RUSTFLAGS'],'compiledSourceEnvironment':source,'vsDevCmd':tool['vsDevCmd'],'vcToolsInstallDir':env.get('VCToolsInstallDir'),'windowsSdkVersion':env.get('WindowsSDKVersion'),'helperExecuted':False,'supervisorExecuted':False,'mfActivated':False,'testScope':'Pure Rust library tests only; no CLI, codec constructor, native Job or supervisor test activation.','nextGate':'Independent exact-source/package review; subsequent handoff/current CI and separately reviewed actual prerequisites before activation.'}
(evidence/'package-receipt.json').write_text(json.dumps(result,indent=2)+'\n')
(repo/'artifacts/latest-offline-mf-package.json').write_text(json.dumps(result,indent=2)+'\n')
print(json.dumps(result,indent=2))
