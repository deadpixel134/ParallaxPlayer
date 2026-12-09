"""Generate a low-load 600 s seek oracle. Four pixel samples identify the epoch."""
import argparse
from pathlib import Path
import subprocess

import imageio_ffmpeg


def encode(path):
    ffmpeg=imageio_ffmpeg.get_ffmpeg_exe()
    # The two top barcode bits transmit one base-four digit of the epoch.
    # The low byte preserves the 0..239 frame index within the epoch.
    cmd=[ffmpeg,"-v","error","-n","-f","rawvideo","-pixel_format","gray","-video_size","164x2",
         "-framerate","60","-i","pipe:0","-vf","scale=164:24:flags=neighbor,pad=960:540:260:256",
         "-c:v","libx264","-preset","ultrafast","-threads","3","-bf","2","-g","60",
         "-pix_fmt","yuv420p","-movflags","+faststart",str(path)]
    with subprocess.Popen(cmd,stdin=subprocess.PIPE) as proc:
        for epoch in range(150):
            frames=bytearray()
            for local in range(240):
                code=local+256*((epoch>>(2*(local%4)))&3)
                row=bytearray(164)
                if local%60<3:row[8:25]=bytes([245])*17
                for bit in range(10):
                    x=58+11*bit
                    if code&(1<<bit):row[x-4:x+5]=bytes([245])*9
                frames.extend(row*2)
            proc.stdin.write(frames)
        proc.stdin.close()
        if proc.wait():raise RuntimeError("ffmpeg failed")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output",type=Path)
    encode(parser.parse_args().output)
