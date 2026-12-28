use std::io::{self, Read, Write};
use tinyasr::{Files, Models, Transcription};

unsafe extern "C" { fn worker_limits() -> bool; }

fn number(input: &mut impl Read) -> io::Result<usize> {
    let mut bytes = [0; 4];
    input.read_exact(&mut bytes)?;
    Ok(u32::from_le_bytes(bytes) as usize)
}

fn block(input: &mut impl Read, max: usize) -> io::Result<Vec<u8>> {
    let n = number(input)?;
    if n > max { return Err(io::ErrorKind::InvalidData.into()); }
    let mut bytes = vec![0; n];
    input.read_exact(&mut bytes)?;
    Ok(bytes)
}

fn reply(text: &str) -> io::Result<()> {
    let mut out = io::stdout().lock();
    out.write_all(&(text.len() as u32).to_le_bytes())?;
    out.write_all(text.as_bytes())?;
    out.flush()
}

fn main() -> io::Result<()> {
    if !unsafe { worker_limits() } { std::process::exit(7); }
    let mut input = io::stdin().lock();
    let mut models = Models::load(Files {
        asr: &block(&mut input, 128 << 20)?,
        vad: &block(&mut input, 8 << 20)?,
    }).unwrap_or_else(|_| std::process::exit(4));
    models.set_threads(std::thread::available_parallelism().map_or(1, |n| n.get().min(4)));
    if Transcription::new(&models, "ru", 4).is_err() { std::process::exit(4); }
    reply("cpu")?;
    while let Ok(count) = number(&mut input) {
        let n = count & 0x7fff_ffff;
        if n > 16000 * 3600 { return Err(io::ErrorKind::InvalidData.into()); }
        let mut bytes = vec![0; n * 2];
        input.read_exact(&mut bytes)?;
        let prompt = block(&mut input, 65536)?;
        let mut file = Transcription::new(&models, "ru", 4).unwrap();
        if let Ok(text) = std::str::from_utf8(&prompt) {
            if !text.is_empty() { file.set_context(&[(text, 1.0)], 0.0); }
        }
        let pcm: Vec<_> = bytes.chunks_exact(2)
            .map(|b| i16::from_le_bytes([b[0], b[1]]) as f32 / 32768.0).collect();
        file.push(&pcm);
        file.finish();
        let mut text = String::new();
        for word in file.flatten() {
            if !word.join && !text.is_empty() { text.push(' '); }
            text.push_str(&word.text);
        }
        reply(&text)?;
    }
    Ok(())
}
