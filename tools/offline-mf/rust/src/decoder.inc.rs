// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow offline extension, 2026-10-27. Only called after the distinct native permit.
pub(crate) struct MfDecoder<'a,'s> { transform: IMFTransform, _encoder: &'a Native<'s> }
impl<'s> Native<'s> {
    pub(crate) fn decoder(&self) -> Result<MfDecoder<'_,'s>, AacEncoderError> {
        unsafe {
            let transform: IMFTransform = CoCreateInstance(&CMSAACDecMFT, None::<&IUnknown>, CLSCTX_INPROC_SERVER)?;
            let input = self.transform.GetOutputCurrentType(self.output_id)?;
            validate_output(&input)?;
            transform.SetInputType(0, &input, 0)?;
            let output=MFCreateMediaType()?;
            output.SetGUID(&MF_MT_MAJOR_TYPE,&MFMediaType_Audio)?;output.SetGUID(&MF_MT_SUBTYPE,&MFAudioFormat_PCM)?;
            for (key,value) in [(MF_MT_AUDIO_SAMPLES_PER_SECOND,44100),(MF_MT_AUDIO_NUM_CHANNELS,2),(MF_MT_AUDIO_BITS_PER_SAMPLE,16),(MF_MT_AUDIO_BLOCK_ALIGNMENT,4),(MF_MT_AUDIO_AVG_BYTES_PER_SECOND,176400)] {output.SetUINT32(&key,value)?;}
            transform.SetOutputType(0,&output,0)?;
            let actual=transform.GetOutputCurrentType(0)?;
            if actual.GetGUID(&MF_MT_SUBTYPE)?!=MFAudioFormat_PCM || actual.GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)?!=44100 || actual.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS)?!=2 || actual.GetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE)?!=16 {return Err(fail("decoder negotiated another format"));}
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,0)?;transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM,0)?;
            Ok(MfDecoder{transform,_encoder:self})
        }
    }
    pub(crate) fn drain_units(&mut self,cancel:&AtomicBool)->Result<Vec<AccessUnit>,AacEncoderError>{
        unsafe{self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM,0)?;self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN,0)?;}
        let mut tail=Vec::new();
        for _ in 0..MAX_PUMP_STEPS {if cancel.load(Ordering::Acquire){return Err(fail("encoder drain cancelled"));}if self.pull_one(&mut tail)?{unsafe{self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING,0)?;}self.ended=true;return Ok(tail);}}
        Err(fail("encoder drain limit"))
    }
}
impl MfDecoder<'_,'_> {
    pub(crate) fn submit(&mut self,unit:&AccessUnit,out:&mut Vec<u8>,cancel:&AtomicBool)->Result<(),AacEncoderError>{
        unsafe{
            let buffer=MFCreateMemoryBuffer(unit.payload.len() as u32)?;let lock=BufferLock::new(&buffer)?;
            if lock.max<unit.payload.len() || lock.pointer.is_null(){return Err(fail("decoder input allocation"));}
            std::ptr::copy_nonoverlapping(unit.payload.as_ptr(),lock.pointer,unit.payload.len());lock.finish()?;buffer.SetCurrentLength(unit.payload.len() as u32)?;
            let sample=MFCreateSample()?;sample.AddBuffer(&buffer)?;sample.SetSampleTime(sample_time_100ns(unit.encoded_origin_samples)?)?;
            sample.SetSampleDuration(sample_time_100ns(unit.encoded_origin_samples+1024)?-sample_time_100ns(unit.encoded_origin_samples)?)?;
            let mut accepted=false;
            for _ in 0..MAX_PUMP_STEPS {
                if cancel.load(Ordering::Acquire){return Err(fail("decode cancelled"));}
                if !accepted {match self.transform.ProcessInput(0,&sample,0){Ok(())=>accepted=true,Err(e) if e.code()==MF_E_NOTACCEPTING=>{},Err(e)=>return Err(e.into())}}
                let before=out.len();let needs=self.pull(out)?;
                if accepted && needs{return Ok(());}
                if !accepted && needs && before==out.len(){return Err(fail("decoder made no progress"));}
            }
        }
        Err(fail("decoder submission pump limit"))
    }
    fn pull(&mut self,out:&mut Vec<u8>)->Result<bool,AacEncoderError>{unsafe{
        let info=self.transform.GetOutputStreamInfo(0)?;
        if info.cbSize>65536 || info.dwFlags&MFT_OUTPUT_STREAM_LAZY_READ.0 as u32!=0{return Err(fail("decoder output capacity/flags"));}
        let provides=info.dwFlags&MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32!=0;
        let can=info.dwFlags&MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES.0 as u32!=0;
        let sample=if provides || can && info.cbSize==0{None}else{if info.cbSize==0{return Err(fail("decoder output size missing"));}let s=MFCreateSample()?;s.AddBuffer(&MFCreateAlignedMemoryBuffer(info.cbSize,alignment_mask(info.cbAlignment)?)?)?;Some(s)};
        let mut output=OutputSlot(MFT_OUTPUT_DATA_BUFFER{dwStreamID:0,pSample:ManuallyDrop::new(sample),dwStatus:0,pEvents:ManuallyDrop::new(None)});let mut status=0;
        match self.transform.ProcessOutput(0,std::slice::from_mut(&mut output.0),&mut status){Err(e) if e.code()==MF_E_TRANSFORM_NEED_MORE_INPUT=>return Ok(true),Err(e)=>return Err(e.into()),Ok(())=>{}}
        if status!=0 || output.0.pEvents.is_some() || output.0.dwStatus & !(MFT_OUTPUT_DATA_BUFFER_INCOMPLETE.0 as u32)!=0{return Err(fail("decoder output change/events"));}
        let sample=output.take_sample().ok_or_else(||fail("decoder missing sample"))?;let total=sample.GetTotalLength()? as usize;
        if total==0 || total>65536 || total%4!=0 || out.len()+total>1024*1024{return Err(fail("decoded PCM bound"));}
        let buffer=sample.ConvertToContiguousBuffer()?;let lock=BufferLock::new(&buffer)?;
        if lock.current!=total || lock.pointer.is_null(){return Err(fail("decoder output length"));}
        out.extend_from_slice(std::slice::from_raw_parts(lock.pointer,total));lock.finish()?;Ok(false)
    }}
    pub(crate) fn finish(&mut self,out:&mut Vec<u8>,cancel:&AtomicBool)->Result<(),AacEncoderError>{
        unsafe{self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM,0)?;self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN,0)?;}
        for _ in 0..MAX_PUMP_STEPS {if cancel.load(Ordering::Acquire){return Err(fail("decoder drain cancelled"));}if self.pull(out)?{unsafe{self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING,0)?;}return Ok(());}}
        Err(fail("decoder drain limit"))
    }
}
impl Drop for MfDecoder<'_,'_>{fn drop(&mut self){unsafe{let _=self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING,0);}}}
