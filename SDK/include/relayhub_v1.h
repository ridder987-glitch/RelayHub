#ifndef RELAYHUB_V1_H
#define RELAYHUB_V1_H
/* Optional legacy two-player discovery and direct handoff. Not v2 tokens. */
#include "relayhub.h"
#include <stdio.h>
#include <string.h>
/* Set only on authenticated relay upgrades. Use the same bearer and URL on resume. */
#define RH_V1_SESSION_HEADER "X-3DS-Session"
#define RH_V1_INITIAL "v2"
#define RH_V1_RESUME "resume"
#define RH_V1_FIELDS_HEADER "X-RelayHub-Fields"
#define RH_V1_OCCUPANCY_HEADER "X-3DS-Occupancy"
#define RH_V1_EVENT_SIZE 160
/* Send only on the public host socket after fields:true in its ready message. */
static inline int rh_v1_fields_event(char out[RH_V1_EVENT_SIZE],const rh_field *f,size_t n){
    char fields[RH_FIELDS_JSON];
    if(!out||rh_fields_json(fields,f,n))return RH_INVALID;
    int bytes=snprintf(out,RH_V1_EVENT_SIZE,"{\"event\":\"fields\",\"fields\":%s}",fields);
    return bytes<0||bytes>=RH_V1_EVENT_SIZE?RH_INVALID:RH_OK;
}
enum rh_v1_op { RH_V1_CREATE, RH_V1_LIST, RH_V1_JOIN, RH_V1_BEAT, RH_V1_CLOSE, RH_V1_RELAY };
typedef struct {
    char path[112],body[208];
    const char *method;
    int needs_bearer;
} rh_v1_request;
static inline int rh_v1_prepare(rh_v1_request *r,enum rh_v1_op op,const char *game,
  const char *name,unsigned port,int udp,int invite,const char *room){
    if(!r)return RH_INVALID;
    memset(r,0,sizeof *r);
    r->method="POST";
    if(op==RH_V1_LIST||op==RH_V1_CREATE){
        if(!game||!*game||strlen(game)>32||strspn(game,"abcdefghijklmnopqrstuvwxyz0123456789_-")!=strlen(game))return RH_INVALID;
        if(op==RH_V1_LIST){
            r->method="GET";snprintf(r->path,sizeof r->path,"/v1/rooms?game=%s",game);
        }else{
            if(!name||strlen(name)>24||strspn(name," ")==strlen(name)||strspn(name,"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 ._-")!=strlen(name)||port<1024||port>65535)return RH_INVALID;
            strcpy(r->path,"/v1/rooms");
            snprintf(r->body,sizeof r->body,"{\"game\":\"%s\",\"name\":\"%s\",\"port\":%u,\"protocol\":\"%s\",\"private\":%s}",game,name,port,udp?"udp":"tcp",invite?"true":"false");
        }
        return 0;
    }
    if(!room)return RH_INVALID;
    size_t n=strlen(room);
    if(!(n==32&&strspn(room,"0123456789abcdef")==32)&&
       !(op==RH_V1_JOIN&&n==8&&strspn(room,"ABCDEFGHJKLMNPQRSTUVWXYZ23456789")==8))return RH_INVALID;
    const char *tail;
    switch(op){
        case RH_V1_JOIN:tail="join";break;
        case RH_V1_BEAT:tail="heartbeat";break;
        case RH_V1_CLOSE:tail="close";break;
        case RH_V1_RELAY:tail="relay";r->method="GET";break;
        default:return RH_INVALID;
    }
    r->needs_bearer=op!=RH_V1_JOIN;
    snprintf(r->path,sizeof r->path,"/v1/rooms/%s/%s",room,tail);
    return 0;
}
#endif
