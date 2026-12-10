#include <stdio.h>
#include <string.h>
#include <libavformat/avformat.h>
#include <libavcodec/avcodec.h>
#include <libavutil/error.h>

static int check_pamf(void) {
    const AVCodec *codec=avcodec_find_decoder_by_name("pcm_pamf");
    if(!codec) return 1;
    AVCodecContext *ctx=avcodec_alloc_context3(codec);
    ctx->sample_rate=48000;
    ctx->bits_per_coded_sample=16;
    av_channel_layout_default(&ctx->ch_layout,2);
    if(avcodec_open2(ctx,codec,NULL)<0)return 2;
    AVPacket *packet=av_packet_alloc();
    AVFrame *frame=av_frame_alloc();
    const uint8_t encoded[]={0x01,0x23,0xfe,0xdc};
    if(av_new_packet(packet,sizeof(encoded))<0) return 3;
    memcpy(packet->data,encoded,sizeof(encoded));
    if(avcodec_send_packet(ctx,packet)<0 || avcodec_receive_frame(ctx,frame)<0) return 4;
    const int16_t *pcm=(const int16_t*)frame->data[0];
    int ok=frame->nb_samples==1 && pcm[0]==0x123 && pcm[1]==-292;
    av_frame_free(&frame); av_packet_free(&packet); avcodec_free_context(&ctx);
    if(ok) puts("pcm_pamf stereo 48000 Hz: both signed samples match");
    return ok?0:5;
}

int main(int argc, char **argv) {
    if(argc==2 && !strcmp(argv[1],"--pamf")) return check_pamf();
    if (argc==1) {
        void *it=NULL;
        const AVCodec *codec;
        while ((codec=av_codec_iterate(&it))) if(av_codec_is_decoder(codec)) puts(codec->name);
        return 0;
    }
    for (int i=1;i<argc;i++) {
        AVFormatContext *format=NULL;
        int error=avformat_open_input(&format,argv[i],NULL,NULL);
        if(error<0 || (error=avformat_find_stream_info(format,NULL))<0) goto fail;
        const AVCodec *codec=NULL;
        int audio = strstr(argv[i],".wav") || strstr(argv[i],".aob");
        int index=av_find_best_stream(format,audio ? AVMEDIA_TYPE_AUDIO : AVMEDIA_TYPE_VIDEO,-1,-1,&codec,0);
        if(index<0) {error=index;goto fail;}
        AVCodecContext *ctx=avcodec_alloc_context3(codec);
        avcodec_parameters_to_context(ctx,format->streams[index]->codecpar);
        ctx->thread_count=2;
        if((error=avcodec_open2(ctx,codec,NULL))<0) goto fail;
        AVPacket *pkt=av_packet_alloc();
        AVFrame *frame=av_frame_alloc();
        int frames=0, goal=strstr(argv[i],"anim.jxl")?2:1;
        while(frames<goal) {
            int at_end=av_read_frame(format,pkt)<0;
            if(at_end || pkt->stream_index==index) {
                error=avcodec_send_packet(ctx,at_end?NULL:pkt);
                if(error<0 && error!=AVERROR_EOF) goto fail;
                while((error=avcodec_receive_frame(ctx,frame))>=0) {
                    if (!frame->data[0]) return 9;
                    if (audio) {
                        if (frame->nb_samples<=0 || frame->sample_rate<=0) return 9;
                        printf("%s %s %d samples at %d Hz\n",argv[i],codec->name,frame->nb_samples,frame->sample_rate);
                        frames++;
                        av_frame_unref(frame);
                        break;
                    }
                    if(frame->width<=0 || frame->height<=0) return 9;
                    printf("%s %s %dx%d frame %d\n",argv[i],codec->name,frame->width,frame->height,++frames);
                    av_frame_unref(frame);
                    if(frames==goal)break;
                }
                if(error<0 && error!=AVERROR(EAGAIN) && error!=AVERROR_EOF)goto fail;
            }
            av_packet_unref(pkt);
            if(at_end)break;
        }
        if(frames<goal) return 8;
        av_frame_free(&frame);
        av_packet_free(&pkt);
        avcodec_free_context(&ctx);
        avformat_close_input(&format);
        continue;
fail:
        fprintf(stderr,"%s: %s\n",argv[i],av_err2str(error));
        return 7;
    }
    return 0;
}
