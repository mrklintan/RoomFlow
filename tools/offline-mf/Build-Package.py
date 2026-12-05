"""Compile/pure-test/inspect only. Never launch either product executable or activate MF."""
from pathlib import Path
import argparse,datetime,hashlib,json,os,shutil,struct,subprocess,tomllib

parser=argparse.ArgumentParser();parser.add_argument('--toolchain-receipt',required=True)
parser.add_argument('--reuse-reviewed-rust-tests-from',help='Reuse unchanged pure Rust test scope at this reviewed source; still compile a new source-bound helper')
args=parser.parse_args()
here=Path(__file__).resolve().parent;repo=here.parent.parent
def read(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def git(*args):return subprocess.check_output(['git','-c','safe.directory='+str(repo),'-C',str(repo),*args]).decode().strip()
source=git('rev-parse','HEAD')
assert len(source)==40 and not git('status','--porcelain'),'Exact clean source required'
reuse=args.reuse_reviewed_rust_tests_from
if reuse:
    assert len(reuse)==40 and all(c in '0123456789abcdef' for c in reuse),'Full reviewed source required'
    git('merge-base','--is-ancestor',reuse,source)
    assert not git('diff',reuse,source,'--','tools/offline-mf/rust','tools/offline-mf/probe-contract.json',
        'src/RoomFlow.AirPlay/OfflineMf/OfflineMfMeasurements.cs'),'Reviewed Rust/probe scope changed'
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
# Preserve the approved toolchain/cache as read-only inputs; all Cargo writes stay in this checkout.
local_cargo=evidence/'cargo-home'
registry_root=Path(tool['cargoHome'])/'registry'
registry=next((registry_root/'index').iterdir()).name
for folder in ['index','cache']:(local_cargo/'registry'/folder/registry).mkdir(parents=True,exist_ok=True)
shutil.copyfile(registry_root/'index'/registry/'config.json',local_cargo/'registry/index'/registry/'config.json')
for package in tomllib.loads((here/'rust/Cargo.lock').read_text())['package']:
    if 'source' not in package:continue
    name=package['name']
    relative=name if len(name)==1 else '2/'+name if len(name)==2 else '3/'+name[0]+'/'+name if len(name)==3 else name[:2]+'/'+name[2:4]+'/'+name
    dest=local_cargo/'registry/index'/registry/'.cache'/relative;dest.parent.mkdir(parents=True,exist_ok=True)
    shutil.copyfile(registry_root/'index'/registry/'.cache'/relative,dest)
    archive=f'{name}-{package["version"]}.crate'
    original=registry_root/'cache'/registry/archive
    assert sha(original).lower()==package['checksum'],'Cached crate does not match the original lock'
    shutil.copyfile(original,local_cargo/'registry/cache'/registry/archive)
env.update(CARGO_HOME=str(local_cargo),RUSTUP_HOME=tool['rustupHome'],RUSTC=tool['rustc'],CARGO_TARGET_DIR=str(evidence/'rust-target'),ROOMFLOW_SOURCE_SHA=source,RUSTFLAGS='-C target-feature=+crt-static')
for key in ['RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTC','CARGO_BUILD_RUSTC_WRAPPER','CARGO_BUILD_RUSTC_WORKSPACE_WRAPPER']:
    env.pop(key,None)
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
run('rust-build',[tool['cargo'],'build','--offline','--locked','--release','--target','x86_64-pc-windows-msvc','--bin','roomflow-offline-mf'],here/'rust')
if not reuse:
    run('rust-pure-tests',[tool['cargo'],'test','--offline','--locked','--release','--target','x86_64-pc-windows-msvc','--lib','--test','actual_probe'],here/'rust')
run('rust-tree',[tool['cargo'],'tree','--offline','--locked','--target','x86_64-pc-windows-msvc','--edges','normal,build'],here/'rust')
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
shutil.copyfile(here/'probe-contract.json',payload/'probe-contract.json')
shutil.copyfile(here/'inert-contract.json',payload/'inert-contract.json')
for name in ['quarantine-recovery-contract.json','Recover-Quarantine.ps1']:
    shutil.copyfile(here/name,payload/name)
shutil.copyfile(repo/'docs/development/P03-WP003-INERT-DELTA.md',payload/'INERT-DELTA.md')
inert=read(here/'inert-contract.json')
assert inert['schema']==1 and len(inert['cases'])==10 and not inert['allowNativeExecution']
shutil.copyfile(repo/'docs/development/P03-OFFLINE-MF.md',payload/'OFFLINE-MF.md')
shutil.copyfile(repo/'docs/development/P03-WP003-MF-EXECUTION.md',payload/'HELD-EXECUTION.md')
contract=read(here/'probe-contract.json')
assert contract['measurementsVersion']==2 and contract['lifecycles']==3 and contract['audioQualified'] is False
config=read(payload/'RoomFlow.OfflineMf.runtimeconfig.json')['runtimeOptions']
assert not config.get('framework') and not config.get('frameworks'),'Global runtime fallback forbidden'
runtime=next(f for f in config['includedFrameworks'] if f['name']=='Microsoft.NETCore.App')
assert runtime['version']=='10.0.13','Runtime pin drift'
assets=read(here/'RoomFlow.OfflineMf/obj/project.assets.json')
runtime_package=next(Path(folder)/f'microsoft.netcore.app.runtime.win-x64/{runtime["version"]}' for folder in assets['packageFolders'] if (Path(folder)/f'microsoft.netcore.app.runtime.win-x64/{runtime["version"]}').exists())
for name in ['LICENSE.TXT','THIRD-PARTY-NOTICES.TXT']:
    shutil.copyfile(runtime_package/name,licenses/('DOTNET-'+name))
files=[{'Path':p.relative_to(payload).as_posix(),'Bytes':p.stat().st_size,'Sha256':sha(p)} for p in sorted(payload.rglob('*')) if p.is_file()]
assert len(files)<=512 and sum(f['Bytes'] for f in files)<=512*1024*1024
manifest={'Version':3,'Source':source,'Workspace':str(repo),'WindowsBuild':'Microsoft Windows NT 10.0.26200.0','Helper':helper.name,'Supervisor':'RoomFlow.OfflineMf.exe','LaunchProfile':'DetachedConsoleHelper.v1','CreationFlags':0x8040C,'WireFrameBytes':65536,'Frames':8,'MeasurementsVersion':2,'Lifecycles':3,'InputSha256':contract['inputSha256'],'InertContractVersion':1,'Policies':inert['policies'],'Files':files}
assert os.sys.getwindowsversion().build==26200,'Package build differs from scoped Windows build'
manifest_path=payload/'offline-mf-manifest.json';manifest_path.write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
assert git('rev-parse','HEAD')==source and not git('status','--porcelain'),'Source moved during build'
result={'source':source,'sourceClean':True,'manifest':str(manifest_path),'manifestSha256':sha(manifest_path),'helperSha256':sha(helper),'supervisorSha256':sha(payload/'RoomFlow.OfflineMf.exe'),'airPlaySha256':sha(payload/'RoomFlow.AirPlay.dll'),'payload':str(payload),'files':len(files),'bytes':sum(f['Bytes'] for f in files),'evidence':str(evidence),'toolchainReceipt':str(receipt_path),'toolchainReceiptSha256':sha(receipt_path),'cargoLockSha256':lock_before,'registryPinsChanged':False,'rustFlags':env['RUSTFLAGS'],'compiledSourceEnvironment':source,'vsDevCmd':tool['vsDevCmd'],'vcToolsInstallDir':env.get('VCToolsInstallDir'),'windowsSdkVersion':env.get('WindowsSDKVersion'),'helperExecuted':False,'supervisorExecuted':False,'mfActivated':False,'testScope':'Pure Rust library and actual-probe codec-stub tests only; no CLI, codec constructor, native Job or supervisor test activation.','nextGate':'Independent exact-source/package review; subsequent handoff/current CI and separately reviewed actual prerequisites before activation.'}
held={'schema':1,'status':'HELD_NOT_AUTHORITY','source':source,'workspace':str(repo),'manifest':str(manifest_path),'manifestSha256':sha(manifest_path),
    'helperSha256':sha(helper),'supervisorSha256':sha(payload/'RoomFlow.OfflineMf.exe'),'probeContractSha256':sha(payload/'probe-contract.json'),
    'command':{'executable':str(payload/'RoomFlow.OfflineMf.exe'),'arguments':['--observe-reviewed-offline-path',str(manifest_path),sha(manifest_path),source,str(repo/'artifacts/offline-mf-evidence'/('WP003-mf-r04-'+source+'-Codec')),'Codec']},
    'context':'Directly verified ordinary non-elevated Windows terminal; no account/executor/sandbox substitution',
    'budgetsMilliseconds':{'work':20000,'oneReap':3000,'ownerFailsafe':30000,'requiredOuterObserver':35000},
    'requiredGates':['Fresh independent exact source/package/numerical review','Conductor affected-prerequisite decision','Publication and exact current CI','Reviewed pinned outer35s observer/dispatch and original receipt destination','Direct ordinary-context verification'],
    'attempts':1,'retryAllowed':False,'allowNativeExecution':False,'allowCapture':False,'allowNetwork':False,'allowSpeakerOutput':False,
    'originals':['request.json','launch.json','coverage-*.json','outer-result.json','owner/checkpoint-*.json','owner/first-stop.bin','owner/codec-measurements.json','owner/supervisor-result.json','ordinary-context record supplied by conductor'],
    'failureRule':'Preserve originals, stop, no retry/repair/reclassification; uncertain cleanup retains durable exclusion',
    'scopeLimit':'Synthetic offline codec only; literal kernel intervals/post-death Job and owner resources remain unmeasured'}
held['inertContractSha256']=sha(payload/'inert-contract.json')
held['inertScopes']=[{'scope':'WP003.mf-r04.'+case['case']+'.'+source,'status':'HELD_NOT_AUTHORITY','policy':case['policy'],
    'attempts':1,'allowNativeExecution':False,'allowMf':False,'requiresRecoveryAfter':case['requiresRecoveryAfter'],
    'command':{'executable':str(payload/'RoomFlow.OfflineMf.exe'),'arguments':['--observe-reviewed-offline-path',str(manifest_path),sha(manifest_path),source,
        str(repo/'artifacts/offline-mf-evidence'/('WP003-mf-r04-'+source+'-'+case['case'])),case['case']]}} for case in inert['cases']]
held['recoveryContractSha256']=sha(payload/'quarantine-recovery-contract.json')
held['recoveryProcedureSha256']=sha(payload/'Recover-Quarantine.ps1')
held['recoveryScopes']=[{'scope':'WP003.mf-r04.Recovery.<accepted-original-run>.'+source,'case':case['case'],
    'source':source,'status':'HELD_MISSING_ACTUAL_ORIGINALS_AND_INDEPENDENT_ACCEPTANCE','allowRecovery':False,'attempts':1,'retryAllowed':False,
    'requiredMarkerBytes':32,'requiredMarkerSha256':None,'requiredRetainedOuterExitAcceptance':True,
    'procedure':str(payload/'Recover-Quarantine.ps1'),'procedureSha256':sha(payload/'Recover-Quarantine.ps1')}
    for case in inert['cases'] if case['requiresRecoveryAfter']]
held['executionSequence']=inert['executionSequence']
held['serialRule']='Stop first unexpected result. Quarantine/death consume and preserve global exclusion; later scopes await separate reviewed recovery. No reset in observer/helper/builder.'
held_path=evidence/'held-execution.json';held_path.write_text(json.dumps(held,indent=2)+'\n')
result['reusedPureRustTestSource']=reuse
if reuse:result['testScope']='No Rust tests executed in this build; unchanged pure Rust/probe scope reused from the recorded reviewed source. New helper compiled only; no CLI, native Job, MF or supervisor activation.'
result.update(heldExecution=str(held_path),heldExecutionSha256=sha(held_path),probeContractSha256=sha(payload/'probe-contract.json'),inertContractSha256=sha(payload/'inert-contract.json'),recoveryContractSha256=sha(payload/'quarantine-recovery-contract.json'),recoveryProcedureSha256=sha(payload/'Recover-Quarantine.ps1'),manifestVersion=3,inertContractVersion=1,measurementsVersion=2,lifecycles=3,inputSha256=contract['inputSha256'])
(evidence/'package-receipt.json').write_text(json.dumps(result,indent=2)+'\n')
(repo/'artifacts/latest-offline-mf-package.json').write_text(json.dumps(result,indent=2)+'\n')
print(json.dumps(result,indent=2))
