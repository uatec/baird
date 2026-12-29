#!/usr/bin/env python3
"""Post every WAV in a directory to an OpenAI-compatible speech-to-text server and
print `name,seconds,text` as CSV (seconds = wall-clock time for the request).

Used to choose the model for Baird's voice server on cuboid (Hey Holly, part D):

    tools/voice/measure_server.py --url http://192.168.50.245:8000 \
        --model Systran/faster-whisper-small.en [samples-dir]

samples-dir defaults to ~/.baird/voice/samples/ (where Baird:VoiceKeepRecordings
keeps requests). Standard library only.
"""

import argparse
import csv
import json
import sys
import time
import urllib.request
import uuid
from pathlib import Path


def transcribe(url: str, wav: Path, model: str, prompt: str, timeout: float) -> str:
    boundary = uuid.uuid4().hex
    fields = {"model": model, "language": "en", "response_format": "json"}
    if prompt:
        fields["prompt"] = prompt
    body = bytearray()
    for name, value in fields.items():
        body += f'--{boundary}\r\nContent-Disposition: form-data; name="{name}"\r\n\r\n{value}\r\n'.encode()
    body += (
        f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{wav.name}"\r\n'
        "Content-Type: audio/wav\r\n\r\n"
    ).encode()
    body += wav.read_bytes() + f"\r\n--{boundary}--\r\n".encode()
    request = urllib.request.Request(
        url.rstrip("/") + "/v1/audio/transcriptions",
        data=bytes(body),
        headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return json.load(response)["text"].strip()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("samples", nargs="?", default="~/.baird/voice/samples/", help="directory of *.wav")
    parser.add_argument("--url", required=True, help="server base URL, e.g. http://192.168.50.245:8000")
    parser.add_argument("--model", default="Systran/faster-whisper-small.en")
    parser.add_argument("--prompt", default="", help="initial prompt, as Baird would send")
    parser.add_argument("--timeout", type=float, default=60.0)
    parser.add_argument("--warmup", action="store_true", help="send the first file once untimed before measuring")
    args = parser.parse_args()

    wavs = sorted(Path(args.samples).expanduser().glob("*.wav"))
    if not wavs:
        print(f"no .wav files in {args.samples}", file=sys.stderr)
        return 1

    if args.warmup:
        transcribe(args.url, wavs[0], args.model, args.prompt, args.timeout)

    out = csv.writer(sys.stdout)
    out.writerow(["name", "seconds", "text"])
    for wav in wavs:
        start = time.perf_counter()
        try:
            text = transcribe(args.url, wav, args.model, args.prompt, args.timeout)
        except Exception as error:  # report and carry on with the rest
            text = f"ERROR: {error}"
        out.writerow([wav.name, f"{time.perf_counter() - start:.2f}", text])
        sys.stdout.flush()
    return 0


if __name__ == "__main__":
    sys.exit(main())
