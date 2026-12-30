/* RelayHub cursor demonstration. Synchronous sample, not a render-loop design. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <curl/curl.h>
#include "relayhub_config.h"
#include "motion.h"
#ifdef __3DS__
#include <3ds.h>
#include <malloc.h>
#elif defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <unistd.h>
#endif
static rh_client c;
static rh_room rooms[RH_LIMIT];
static int run_game(int host,const char *join_id,const char *code){
    rh_https *h=rh_open(RH_SERVER_URL,RH_SERVER_PIN,RH_CA_FILE);
    if(!h){puts("Check URL, CA path and pin configuration.");return RH_INVALID;}
    int rc=rh_init(&c,rh_curl,h,RH_GAME,RH_VERSION);
    if(!rc&&host)rc=rh_create(&c,"Cursor demo",8,0);
    if(!rc&&!host){
        size_t count=0;
        if(!join_id){
            rc=rh_list(&c,rooms,&count);
            if(!rc&&!count){puts("No open rooms. Start a host first.");rh_close(h);return RH_INVALID;}
            if(!rc)join_id=rooms[0].id;
        }
        if(!rc)rc=rh_join(&c,join_id,code);
    }
    if(rc){rh_close(h);return rc;}
    printf("Room %s / slot %u\n",c.session.id,c.session.slot);
    world state={0};
    #ifdef __3DS__
    for(;;){
#else
    for(unsigned tick=0;;tick++){
#endif
        int dx=0,dy=0;
#ifdef __3DS__
        if(!aptMainLoop())break;
        hidScanInput();
        if(hidKeysDown()&KEY_START)break;
        u32 held=hidKeysHeld();
        dx=!!(held&KEY_RIGHT)-!!(held&KEY_LEFT);
        dy=!!(held&KEY_DOWN)-!!(held&KEY_UP);
#else
        if(tick>=300)break;
        dx=tick%80<40?1:-1;
#endif
        rc=move_and_sync(&c,&state,dx,dy);
        if(rc==403&&!host){
            puts("Session ended. The host may have left or access expired.");
            rc=0;
            break;
        }
        if(rc)break;
#ifdef __3DS__
        printf("\x1b[6;1H");
#endif
        for(unsigned i=0;i<c.session.capacity;i++){
            avatar a=state.peers[i];
            if(a.known)printf("P%u  x=%3u y=%3u   \n",i+1,a.x,a.y);
            else printf("P%u  ---           \n",i+1);
        }
        fflush(stdout);
#ifdef __3DS__
        gfxFlushBuffers();gfxSwapBuffers();gspWaitForVBlank();svcSleepThread(100000000LL);
#elif defined(_WIN32)
        Sleep(100);
#else
        usleep(100000);
#endif
    }
    int leave=c.session.id[0]?rh_leave(&c):0;
    rh_close(h);
    return rc?rc:leave;
}
#ifdef __3DS__
int main(void){
    gfxInitDefault();consoleInit(GFX_TOP,NULL);
    u32 *buffer=memalign(0x1000,0x100000);
    int fs=R_SUCCEEDED(romfsInit()),net=buffer&&R_SUCCEEDED(socInit(buffer,0x100000));
    int curl=net&&curl_global_init(CURL_GLOBAL_DEFAULT)==CURLE_OK;
    if(fs&&curl){
        puts("RelayHub / cursor demo\nA: host  B: join first public room\nD-pad: move  START: quit");
        while(aptMainLoop()){
            hidScanInput();u32 keys=hidKeysDown();
            if(keys&KEY_START)break;
            if(keys&(KEY_A|KEY_B)){
                int rc=run_game((keys&KEY_A)!=0,NULL,NULL);
                printf("Finished: %d. A/B retry, START quit.\n",rc);
            }
            gfxFlushBuffers();gfxSwapBuffers();gspWaitForVBlank();
        }
    }
    if(curl)curl_global_cleanup();
    if(net)socExit();
    if(fs)romfsExit();
    free(buffer);gfxExit();return 0;
}
#else
int main(int argc,char **argv){
    if(argc<2||(strcmp(argv[1],"host")&&strcmp(argv[1],"join"))){
        puts("cursor host | cursor join [room-id [private-code]]");return 2;
    }
    if(curl_global_init(CURL_GLOBAL_DEFAULT)!=CURLE_OK)return 2;
    int result=run_game(!strcmp(argv[1],"host"),argc>2?argv[2]:NULL,argc>3?argv[3]:NULL);
    curl_global_cleanup();
    if(result)fprintf(stderr,"RelayHub status %d\n",result);
    return result?1:0;
}
#endif
