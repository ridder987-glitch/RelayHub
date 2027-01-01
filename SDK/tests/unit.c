#ifdef NDEBUG
#undef NDEBUG
#endif
#include <assert.h>
#include <string.h>
#include <stdio.h>
#include "../sample/motion.h"
#include "relayhub_v1.h"
static uint8_t response[RH_REPLY];
static size_t size;
static int outage,deny,attempts,submitted;
static void reply(const char *s){strcpy((char*)response,s);size=strlen(s);}
static int mock(void *ctx,const char *path,const char *auth,const void *body,size_t n,int binary,uint8_t *out,size_t *len){
    (void)ctx;(void)path;(void)auth;(void)body;(void)n;(void)binary;
    if(strstr(path,"/sync")){
        if(n)submitted++;
        if(outage){outage--;return RH_IO;}
    }
    if(strstr(path,"/resume")){
        attempts++;
        assert(auth&&body&&!n&&!binary);
        if(outage){outage--;return RH_IO;}
        if(deny)return 403;
    }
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
    rh_field meta[]={{"map",-1},{"round",INT32_MAX},{"level",INT32_MIN},{"a_b3",0}};
    char fields[RH_FIELDS_JSON],event[RH_V1_EVENT_SIZE];
    assert(!rh_fields_json(fields,meta,4));
    assert(!strcmp(fields,"{\"map\":-1,\"round\":2147483647,\"level\":-2147483648,\"a_b3\":0}"));
    assert(!rh_v1_fields_event(event,meta,4)&&strstr(event,fields));
    assert(!rh_fields_json(fields,NULL,0)&&!strcmp(fields,"{}"));
    assert(rh_fields_json(fields,meta,5)==RH_INVALID);
    strcpy(meta[3].key,"level");assert(rh_fields_json(fields,meta,4)==RH_INVALID);
    strcpy(meta[3].key,"bad\"");assert(rh_fields_json(fields,meta,4)==RH_INVALID);
    memset(meta[3].key,'x',sizeof meta[3].key);assert(rh_fields_json(fields,meta,4)==RH_INVALID);
    const char *row="{\"rooms\":[{\"id\":\"123456789abc\",\"name\":\"A\",\"players\":8,\"capacity\":8,\"fields\":{";
    const char *cases[]={"\"x\":-2147483648,\"y\":2147483647","\"x\":-2147483649","\"x\":2147483648",
        "\"x\":- 1","\"x\":01","\"x\":1.2","\"x\":0,\"x\":1","\"Y\":1","\"0x\":1","\"abcdefghijklm\":1",
        "\"a\":0,\"b\":0,\"c\":0,\"d\":0,\"e\":1"};
    for(unsigned i=0;i<sizeof cases/sizeof cases[0];i++){
        size=(size_t)snprintf((char*)response,sizeof response,"%s%s}}]}",row,cases[i]);
        int rc=rh_list_details(&c,rooms,&found);
        if(!i)assert(!rc&&found==1&&rooms[0].field_count==2&&rooms[0].fields[0].value==INT32_MIN&&rooms[0].fields[1].value==INT32_MAX);
        else assert(rc==RH_PROTOCOL&&!found);
    }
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
    outage=1;assert(rh_sync(&c,NULL,0,NULL,NULL)==RH_IO&&!attempts);
    rh_auto_resume(&c,1);
    reply("{\"ok\":true,\"capacity\":8,\"players\":2,\"slot\":0}");
    submitted=0;outage=2;
    assert(rh_sync(&c,frame,7,NULL,NULL)==RH_IO&&attempts==1);
    assert(rh_sync(&c,frame,7,NULL,NULL)==RH_RESUMED&&attempts==2&&submitted==1&&!c.members);
    assert(rh_resume(&c)==RH_OK&&attempts==3);
    reply("{\"ok\":true,\"slot\":1,\"capacity\":8,\"players\":2}");
    assert(rh_resume(&c)==RH_PROTOCOL);
    deny=1;assert(rh_resume(&c)==403&&!c.session.id[0]&&!c.members);
    assert(rh_resume(&c)==RH_INVALID);
    puts("PASS custom fields, int32 bounds, v1 host event and automatic resume without input replay");
    rh_forget(&c);assert(!c.session.id[0]&&!c.members);
    puts("PASS parser bounds, malformed batches, max frames, movement codec");
}
