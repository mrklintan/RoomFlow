// SPDX-License-Identifier: GPL-3.0-only
use crate::protocol;
#[derive(PartialEq,Eq,Debug)]
pub enum Case {Codec,CleanPrePermit,StalledControl,StalledData,Cancellation,HelperCrash,RetainedDescendant,UncertainCleanup,OwnerDeathAfterCreation,OwnerDeathBeforeResume,OwnerDeathPrePermit}
impl Case {
 pub fn parse(s:&str)->std::io::Result<Self>{Ok(match s{
  "Codec"=>Self::Codec,"CleanPrePermit"=>Self::CleanPrePermit,"StalledControl"=>Self::StalledControl,"StalledData"=>Self::StalledData,
  "Cancellation"=>Self::Cancellation,"HelperCrash"=>Self::HelperCrash,"RetainedDescendant"=>Self::RetainedDescendant,"UncertainCleanup"=>Self::UncertainCleanup,
  "OwnerDeathAfterCreation"=>Self::OwnerDeathAfterCreation,"OwnerDeathBeforeResume"=>Self::OwnerDeathBeforeResume,"OwnerDeathPrePermit"=>Self::OwnerDeathPrePermit,
  _=>return Err(protocol::invalid())})}
 pub fn admit_inert(&self,kind:u32)->std::io::Result<()> {
  let expected=match self{Self::Codec|Self::StalledControl=>return Err(protocol::invalid()),Self::StalledData|Self::HelperCrash=>7,_=>5};
  if kind==expected{Ok(())}else{Err(protocol::invalid())}
 }
}
#[cfg(test)]mod tests {
 use super::*;
 #[test]fn no_inert_case_can_admit_native_permit_or_default_to_codec(){
  for name in ["CleanPrePermit","StalledControl","StalledData","Cancellation","HelperCrash","RetainedDescendant","UncertainCleanup","OwnerDeathAfterCreation","OwnerDeathBeforeResume","OwnerDeathPrePermit"]{
   let case=Case::parse(name).unwrap();assert_ne!(case,Case::Codec);assert!(case.admit_inert(2).is_err());
   for kind in [0,1,3,4,6,8,99]{assert!(case.admit_inert(kind).is_err());}
   assert_eq!(case.admit_inert(7).is_ok(),matches!(case,Case::StalledData|Case::HelperCrash));
   assert_eq!(case.admit_inert(5).is_ok(),!matches!(case,Case::StalledData|Case::HelperCrash|Case::StalledControl));
  }
  for name in ["","0","Codec ","codec","Inspect","OfflineMf"]{assert!(Case::parse(name).is_err());}
  assert!(Case::Codec.admit_inert(2).is_err());
 }
}
