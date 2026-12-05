from pathlib import Path
import xml.etree.ElementTree as ET
import hashlib, uuid

root=Path(__file__).parent
import sys
if len(sys.argv) != 3:
    raise SystemExit("Usage: python make-installer.py PUBLISH_DIRECTORY OUTPUT_WXS")
payload=Path(sys.argv[1]).resolve()
output=Path(sys.argv[2]).resolve()
assert (payload/'RoomFlow.App.exe').is_file()
ns='http://schemas.microsoft.com/wix/2006/wi';ET.register_namespace('',ns)
def node(parent,tag,**attrs):return ET.SubElement(parent,'{'+ns+'}'+tag,{k:str(v) for k,v in attrs.items()})
def ident(prefix,text):return prefix+hashlib.sha256(text.encode()).hexdigest()[:24]
w=ET.Element('{'+ns+'}Wix')
p=node(w,'Product',Id='*',Name='RoomFlow',Language=1033,Version='1.0.41',Manufacturer='RoomFlow',UpgradeCode='BC92BC4B-30D5-4DE3-B533-705AD73C3028')
node(p,'Package',InstallerVersion=500,Compressed='yes',InstallScope='perUser',InstallPrivileges='limited',Platform='x64',Description='RoomFlow 1.0.41',Comments='Per-user installation')
node(p,'Condition',Message='RoomFlow supports installation for the current user only.').text='NOT ALLUSERS'
node(p,'MajorUpgrade',Schedule='afterInstallInitialize',DowngradeErrorMessage='A newer version of RoomFlow is already installed.')
node(p,'MediaTemplate',EmbedCab='yes',CompressionLevel='high')
node(p,'Property',Id='ARPPRODUCTICON',Value='RoomFlowIcon')
node(p,'Property',Id='ARPNOMODIFY',Value='1')
icon=root.parent/'src/RoomFlow.App/Assets/RoomFlow.ico'
node(p,'Icon',Id='RoomFlowIcon',SourceFile=icon)
node(p,'Binary',Id='RoomFlowUiIcon',SourceFile=icon)
target=node(p,'Directory',Id='TARGETDIR',Name='SourceDir')
local=node(target,'Directory',Id='LocalAppDataFolder')
programs=node(local,'Directory',Id='UserProgramsFolder',Name='Programs')
install=node(programs,'Directory',Id='INSTALLFOLDER',Name='RoomFlow')
menu=node(target,'Directory',Id='ProgramMenuFolder')
node(menu,'Directory',Id='RoomFlowMenuFolder',Name='RoomFlow')
node(target,'Directory',Id='DesktopFolder')
feature=node(p,'Feature',Id='Complete',Title='RoomFlow',Level=1,Absent='disallow')
directories={Path('.'):install}
files=sorted(f for f in payload.rglob('*') if f.is_file())
for folder in sorted({f.parent.relative_to(payload) for f in files},key=lambda a:(len(a.parts),str(a))):
    if folder!=Path('.'):
        directories[folder]=node(directories[folder.parent],'Directory',Id=ident('Dir_',folder.as_posix()),Name=folder.name)
    did=directories[folder].attrib['Id']; key=folder.as_posix()
    cid=ident('Cmp_',key)
    c=node(directories[folder],'Component',Id=cid,Guid=str(uuid.uuid5(uuid.NAMESPACE_URL,'roomflow:per-user:'+key)).upper(),Win64='yes')
    node(c,'RegistryValue',Root='HKCU',Key='Software\RoomFlow\Installer',Name=cid,Type='string',Value='[INSTALLFOLDER]',KeyPath='yes')
    for f in files:
        if f.parent.relative_to(payload)!=folder:continue
        fid='AppExecutable' if f.name=='RoomFlow.App.exe' else ident('File_',f.relative_to(payload).as_posix())
        node(c,'File',Id=fid,Name=f.name,Source=f)
    node(c,'RemoveFolder',Id=ident('Remove_',key),Directory=did,On='uninstall')
    if folder==Path('.'):
        for sid,directory in [('StartMenuShortcut','RoomFlowMenuFolder'),('DesktopShortcut','DesktopFolder')]:
            node(c,'Shortcut',Id=sid,Directory=directory,Name='RoomFlow',Description='Windows audio for your rooms',Target='[#AppExecutable]',WorkingDirectory='INSTALLFOLDER',Icon='RoomFlowIcon',IconIndex=0)
        node(c,'RemoveFolder',Id='RemoveRoomFlowMenu',Directory='RoomFlowMenuFolder',On='uninstall')
        node(c,'RemoveFolder',Id='RemoveEmptyUserPrograms',Directory='UserProgramsFolder',On='uninstall')
    node(feature,'ComponentRef',Id=cid)

ui=node(p,'UI',Id='RoomFlowUI')
node(ui,'TextStyle',Id='NormalFont',FaceName='Segoe UI',Size=9)
node(ui,'TextStyle',Id='TitleFont',FaceName='Segoe UI',Size=15,Bold='yes')
node(ui,'TextStyle',Id='WixUI_Font_Title',FaceName='Segoe UI',Size=9,Bold='yes')
node(ui,'Property',Id='DefaultUIFont',Value='NormalFont')
for name in ['ErrorDlg','FilesInUse','MsiRMFilesInUse','CancelDlg']:
    node(ui,'DialogRef',Id=name)
def dialog(name,title,heading,body,button='Finish',result='Return'):
    d=node(ui,'Dialog',Id=name,Width=370,Height=210,Title=title)
    node(d,'Control',Id='AppIcon',Type='Icon',X=18,Y=20,Width=32,Height=32,Text='RoomFlowUiIcon',FixedSize='yes')
    node(d,'Control',Id='Title',Type='Text',X=64,Y=20,Width=288,Height=45,Text='{\TitleFont}'+heading,NoPrefix='yes')
    node(d,'Control',Id='Body',Type='Text',X=22,Y=78,Width=326,Height=75,Text=body,NoPrefix='yes')
    node(d,'Control',Id='Line',Type='Line',X=0,Y=171,Width=370,Height=0)
    b=node(d,'Control',Id='Finish',Type='PushButton',X=278,Y=183,Width=70,Height=18,Default='yes',Cancel='yes' if name!='WelcomeRoomFlow' else 'no',Text=button)
    pub=node(b,'Publish',Event='EndDialog',Value=result);pub.text='1'
    return d
welcome=dialog('WelcomeRoomFlow','RoomFlow [ProductVersion] Setup','Welcome to RoomFlow [ProductVersion]','Click Next to install RoomFlow for your Windows user account.\n\nThe installer creates desktop and Start menu shortcuts.','Next >')
b=node(welcome,'Control',Id='Cancel',Type='PushButton',X=198,Y=183,Width=70,Height=18,Cancel='yes',Text='Cancel');node(b,'Publish',Event='EndDialog',Value='Exit').text='1'
success=dialog('SuccessRoomFlow','RoomFlow [ProductVersion]','Installation successful','RoomFlow [ProductVersion] is ready to use. Open RoomFlow from the desktop or Start menu.')
node(success.find('{'+ns+'}Control[@Id="Title"]'),'Condition',Action='hide').text='REMOVE="ALL"'
node(success.find('{'+ns+'}Control[@Id="Body"]'),'Condition',Action='hide').text='REMOVE="ALL"'
c=node(success,'Control',Id='RemovedTitle',Type='Text',X=64,Y=20,Width=288,Height=45,Text='{\TitleFont}Uninstall successful',Hidden='yes');node(c,'Condition',Action='show').text='REMOVE="ALL"'
c=node(success,'Control',Id='RemovedBody',Type='Text',X=22,Y=78,Width=326,Height=75,Text='RoomFlow has been removed. Your saved settings have been kept.',Hidden='yes');node(c,'Condition',Action='show').text='REMOVE="ALL"'
dialog('FailedRoomFlow','RoomFlow [ProductVersion]','Installation failed','RoomFlow setup could not complete. No successful installation is reported. Close this window and try again after correcting the reported error.',result='Exit')
dialog('CancelledRoomFlow','RoomFlow [ProductVersion]','Installation cancelled','RoomFlow setup was cancelled.',result='Exit')
maint=dialog('MaintainRoomFlow','RoomFlow [ProductVersion] Setup','RoomFlow is installed','Choose Repair to reinstall RoomFlow, or Remove to uninstall it. Your saved settings are kept.','Repair')
repair=maint.find('{'+ns+'}Control[@Id="Finish"]')
for child in list(repair):repair.remove(child)
for order,event,value in [(1,'[REINSTALL]','ALL'),(2,'[REINSTALLMODE]','amus'),(3,'EndDialog','Return')]:node(repair,'Publish',Event=event,Value=value,Order=order).text='1'
b=node(maint,'Control',Id='Remove',Type='PushButton',X=198,Y=183,Width=70,Height=18,Text='Remove');node(b,'Publish',Event='[REMOVE]',Value='ALL',Order=1).text='1';node(b,'Publish',Event='EndDialog',Value='Return',Order=2).text='1'
b=node(maint,'Control',Id='Cancel',Type='PushButton',X=118,Y=183,Width=70,Height=18,Cancel='yes',Text='Cancel');node(b,'Publish',Event='EndDialog',Value='Exit').text='1'
# Repair is default; the Cancel button is the sole Escape target.
repair.set('Cancel','no')
progress=node(ui,'Dialog',Id='ProgressRoomFlow',Width=370,Height=210,Title='RoomFlow [ProductVersion] Setup',Modeless='yes')
node(progress,'Control',Id='Title',Type='Text',X=22,Y=20,Width=326,Height=40,Text='{\TitleFont}RoomFlow [ProductVersion] Setup')
node(progress,'Control',Id='Description',Type='Text',X=22,Y=72,Width=326,Height=25,Text='Please wait while setup updates RoomFlow.')
c=node(progress,'Control',Id='Action',Type='Text',X=22,Y=108,Width=326,Height=25);node(c,'Subscribe',Event='ActionText',Attribute='Text')
c=node(progress,'Control',Id='Progress',Type='ProgressBar',X=22,Y=140,Width=326,Height=12,ProgressBlocks='yes');node(c,'Subscribe',Event='SetProgress',Attribute='Progress')
b=node(progress,'Control',Id='Cancel',Type='PushButton',X=278,Y=183,Width=70,Height=18,Cancel='yes',Text='Cancel');node(b,'Publish',Event='SpawnDialog',Value='CancelDlg').text='1'
seq=node(ui,'InstallUISequence')
node(seq,'Show',Dialog='WelcomeRoomFlow',Sequence=1290).text='NOT Installed AND NOT REMOVE'
node(seq,'Show',Dialog='MaintainRoomFlow',Sequence=1291).text='Installed AND NOT REMOVE'
node(seq,'Show',Dialog='ProgressRoomFlow',Before='ExecuteAction')
node(seq,'Show',Dialog='SuccessRoomFlow',OnExit='success')
node(seq,'Show',Dialog='FailedRoomFlow',OnExit='error')
node(seq,'Show',Dialog='CancelledRoomFlow',OnExit='cancel')
admin=node(ui,'AdminUISequence')
node(admin,'Show',Dialog='SuccessRoomFlow',OnExit='success')
node(admin,'Show',Dialog='FailedRoomFlow',OnExit='error')
node(admin,'Show',Dialog='CancelledRoomFlow',OnExit='cancel')
node(p,'UIRef',Id='WixUI_Common')
ET.indent(w,space='  ')
ET.ElementTree(w).write(output,encoding='utf-8',xml_declaration=True)
print(f'Generated MSI authoring: {len(files)} files, {len(directories)} directory components')
