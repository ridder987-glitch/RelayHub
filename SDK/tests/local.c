#ifdef NDEBUG
#undef NDEBUG
#endif
/* Windows-only loopback fixture. Never link this file into a game. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#include "relayhub.h"
#include <stdio.h>
#include <string.h>
#include <assert.h>
static HINTERNET conn;
static int fail_sync;
static int request(void *ctx,const char *path,const char *token,const void *body,size_t len,int binary,uint8_t*out,size_t*size){
    (void)ctx;
    if(fail_sync&&strstr(path,"/sync")){fail_sync=0;return RH_IO;}
    wchar_t wpath[256],headers[512];
    assert(MultiByteToWideChar(CP_UTF8,0,path,-1,wpath,256)>0);
    HINTERNET r=WinHttpOpenRequest(conn,body?L"POST":L"GET",wpath,NULL,NULL,NULL,0);
    assert(r);
    DWORD no=WINHTTP_DISABLE_REDIRECTS;
    assert(WinHttpSetOption(r,WINHTTP_OPTION_DISABLE_FEATURE,&no,sizeof no));
    swprintf(headers,512,L"Content-Type: application/%ls\r\n",binary?L"octet-stream":L"json");
    if(token){
        wchar_t auth[128];swprintf(auth,128,L"Authorization: Bearer %hs\r\n",token);
        wcscat(headers,auth);
    }
    assert(WinHttpSendRequest(r,headers,(DWORD)-1,len?(void*)body:NULL,(DWORD)len,(DWORD)len,0));
    assert(WinHttpReceiveResponse(r,NULL));
    DWORD code=0,n=sizeof code;
    assert(WinHttpQueryHeaders(r,WINHTTP_QUERY_STATUS_CODE|WINHTTP_QUERY_FLAG_NUMBER,NULL,&code,&n,NULL));
    size_t used=0;
    do{
        assert(WinHttpReadData(r,out+used,(DWORD)(*size-used),&n));
        used+=n;
    }while(n);
    *size=used;WinHttpCloseHandle(r);
    return (int)code;
}
static rh_client c[9]; static rh_room rooms[RH_LIMIT];static unsigned messages;
static void frame(void *arg,unsigned slot,const uint8_t *p,size_t n){
    (void)arg;assert(slot==0&&n==RH_PACKET&&p[1023]==123);messages++;
}
#define OK(x) do{int rc=(x);if(rc){fprintf(stderr,"line %d error %d\n",__LINE__,rc);return 1;}}while(0)
int main(void){
    HINTERNET http=WinHttpOpen(L"RelayHub fixture",WINHTTP_ACCESS_TYPE_NO_PROXY,NULL,NULL,0);
    conn=WinHttpConnect(http,L"127.0.0.1",41938,0);assert(conn);
    for(unsigned i=0;i<9;i++)OK(rh_init(&c[i],request,NULL,"sdk-test",1));
    rh_field fields[]={{"region",2},{"stage",INT32_MIN}};
    OK(rh_create_with_fields(c,"SDK <smoke> & test",8,fields,2));
    size_t count=0;OK(rh_list(c+1,rooms,&count));
    int match=0;
    for(size_t i=0;i<count;i++)if(!strcmp(rooms[i].id,c->session.id))match=!strcmp(rooms[i].name,"SDK <smoke> & test");
    assert(match);
    OK(rh_list_details(c+1,rooms,&count));
    assert(count==1&&rooms[0].field_count==2);
    OK(rh_set_fields(c,fields+1,1));
    for(unsigned i=1;i<8;i++){OK(rh_join(c+i,c->session.id,""));assert(c[i].session.slot==i);}
    assert(rh_join(c+8,c->session.id,"")==409);
    uint8_t packet[RH_PACKET]={0};packet[1023]=123;
    OK(rh_sync(c,packet,sizeof packet,NULL,NULL));
    for(unsigned i=1;i<8;i++){OK(rh_sync(c+i,NULL,0,frame,NULL));assert(c[i].members==255);}
    assert(messages==7);
    OK(rh_list(c+8,rooms,&count));assert(!count);
    OK(rh_list_details(c+8,rooms,&count));
    assert(count==1&&rooms[0].players==8&&rooms[0].field_count==1&&rooms[0].fields[0].value==INT32_MIN);
    assert(rh_set_fields(c+1,NULL,0)==RH_INVALID);
    OK(rh_set_fields(c,NULL,0));
    OK(rh_list_details(c+8,rooms,&count));assert(count==1&&rooms[0].field_count==0);
    OK(rh_sync(c,packet,sizeof packet,NULL,NULL));
    for(unsigned i=0;i<8;i++){
        rh_auto_resume(c+i,1);
        fail_sync=1;
        assert(rh_sync(c+i,packet,sizeof packet,NULL,NULL)==RH_RESUMED&&c[i].session.slot==i);
        OK(rh_sync(c+i,NULL,0,frame,NULL));assert(c[i].members==255);
    }
    assert(messages==7);
    puts("PASS eight recovered slots, full listing, public field replacement and clear, inbound queue reset");
    for(unsigned i=7;i;i--)OK(rh_leave(c+i));
    OK(rh_leave(c));
    OK(rh_create(c,"Private",2,1));
    assert(rh_join(c+1,c->session.id,"")==404);
    OK(rh_join(c+1,c->session.id,c->session.code));
    assert(rh_set_fields(c,NULL,0)==RH_INVALID);OK(rh_resume(c+1));
    OK(rh_leave(c));assert(rh_sync(c+1,NULL,0,NULL,NULL)==403);
    WinHttpCloseHandle(conn);WinHttpCloseHandle(http);
    puts("PASS public 8, full, 1024-byte broadcast, mask, leaves, private 2, wrong code, host close");
}
