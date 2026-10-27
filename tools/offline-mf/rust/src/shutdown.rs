// SPDX-License-Identifier: GPL-3.0-only
// Pure one-attempt lifecycle guard. Actual callback is MFShutdown on the owning worker.
pub(crate) struct CheckedShutdown<F: FnMut()->Result<(),i32>> {
    call: F,
    result: Option<Result<(),i32>>,
}
impl<F: FnMut()->Result<(),i32>> CheckedShutdown<F> {
    pub(crate) fn new(call:F)->Self { Self { call, result:None } }
    pub(crate) fn finish(&mut self)->Result<(),i32> {
        if let Some(result)=self.result { return result; }
        let result=(self.call)(); self.result=Some(result); result
    }
}
impl<F: FnMut()->Result<(),i32>> Drop for CheckedShutdown<F> {
    fn drop(&mut self) { let _=self.finish(); } // Fallback only; finish caches even failed HRESULT.
}
#[cfg(test)]mod tests {
    use super::*;
    #[test]fn explicit_success_or_failure_never_retries_on_drop(){
        for result in [Ok(()),Err(-2147467259)] {
            let mut count=0;
            { let mut guard=CheckedShutdown::new(||{count+=1;result});assert_eq!(guard.finish(),result);assert_eq!(guard.finish(),result); }
            assert_eq!(count,1);
        }
    }
    #[test]fn abandoned_scope_uses_one_fallback_without_native_activation(){
        let mut count=0;{let _guard=CheckedShutdown::new(||{count+=1;Err(-2147467259)});}assert_eq!(count,1);
    }
}
