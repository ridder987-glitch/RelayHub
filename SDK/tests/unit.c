#ifdef NDEBUG
#undef NDEBUG
#endif
#include <assert.h>
#include <string.h>
#include <stdio.h>
#include "../sample/motion.h"
static uint8_t response[RH_REPLY];
static size_t size;
static int mock(void *ctx,const char *path,const char *auth,const void *body,size_t n,int binary,uint8_t *out,size_t *len){
    (void)ctx;(void)path;(void)auth;(void)body;(void)n;(void)binary;
    assert(size<=*len);
    memcpy(out,response,size);*len=size;return 200;
}
static int callbacks;
static void count(void *ctx,unsigned i,const uint8_t *p,size_t n){
    (void)ctx;(void)i;(void)p;(void)n;callbacks++;
}
int main(void){
    static rh_client c;
    static rh_room rooms[RH_LIMIT];
    world w={0};size_t found=99;
    assert(rh_init(&c,mock,NULL,"x&",-1)==RH_INVALID);
    assert(!rh_init(&c,mock,NULL,"demo",1));
    assert(rh_create(&c,"bad\"",2,0)==RH_INVALID);
    assert(rh_create(&c,"demo",9,0)==RH_INVALID);
    strcpy((char*)response,"{\"rooms\":[{\"players\":1,\"id\":\"123456789abc\",\"capacity\":8,\"name\":\"\\u003cDemo\\u003e\"}]}");
    size=strlen((char*)response);
    assert(!rh_list(&c,rooms,&found)&&found==1&&!strcmp(rooms[0].name,"<Demo>"));
    size--;assert(rh_list(&c,rooms,&found)==RH_PROTOCOL&&!found);
    strcpy(c.session.id,"123456789abc");c.session.capacity=8;
    uint8_t frame[]={3,1,3,0,1,19,23};
    memcpy(response,frame,sizeof frame);size=sizeof frame;
    assert(!move_and_sync(&c,&w,1,0)&&w.peers[1].x==19&&w.peers[1].y==23);
    size++;assert(rh_sync(&c,NULL,0,count,NULL)==RH_PROTOCOL&&!callbacks);
    size=sizeof frame;response[1]=8;assert(rh_sync(&c,NULL,0,count,NULL)==RH_PROTOCOL);
    response[1]=0;assert(rh_sync(&c,NULL,0,count,NULL)==RH_PROTOCOL);
    response[1]=1;response[0]=1;assert(rh_sync(&c,NULL,0,count,NULL)==RH_PROTOCOL);
    response[0]=255;
    size=1;
    for(int i=0;i<32;i++){response[size]=1;response[size+1]=0;response[size+2]=4;size+=1027;}
    assert(size==RH_REPLY&&!rh_sync(&c,NULL,0,count,NULL)&&callbacks==32);
    response[3]=5;assert(rh_sync(&c,NULL,0,count,NULL)==RH_PROTOCOL&&callbacks==32);
    assert(rh_sync(&c,frame,1025,count,NULL)==RH_INVALID);
    rh_forget(&c);assert(!c.session.id[0]&&!c.members);
    puts("PASS parser bounds, malformed batches, max frames, movement codec");
}
