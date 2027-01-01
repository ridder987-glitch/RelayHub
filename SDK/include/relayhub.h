#ifndef RELAYHUB_H
#define RELAYHUB_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
enum { RH_OK=0, RH_RESUMED=1, RH_INVALID=-1, RH_IO=-2, RH_PROTOCOL=-3,
       RH_FIELDS=4, RH_FIELDS_JSON=128, RH_LIMIT=30, RH_PACKET=1024, RH_REPLY=32865 };
typedef struct { char key[13]; int32_t value; } rh_field;
typedef struct {
    char id[13], name[33];
    unsigned players, capacity;
    size_t field_count;
    rh_field fields[RH_FIELDS];
} rh_room;
typedef struct {
    char id[13], token[65], code[9];
    unsigned slot, capacity;
} rh_session;
/* Return HTTP status or negative error. GET iff body == NULL. */
typedef int (*rh_request)(void *ctx,const char *path,const char *token,
    const void *body,size_t len,int binary,uint8_t *out,size_t *outlen);
typedef void (*rh_receive)(void *ctx,unsigned slot,const uint8_t *data,size_t len);
typedef struct {
    rh_request request;
    void *ctx;
    char game[33];
    int version;
    rh_session session;
    uint8_t members;
    uint8_t reply[RH_REPLY];
    uint8_t auto_resume, resume_pending;
} rh_client;
/* Non-reentrant. Keep one client on a worker. Callbacks borrow payloads until return. */
int rh_init(rh_client *c,rh_request request,void *ctx,const char *game,int version);
int rh_list(rh_client *c,rh_room rooms[RH_LIMIT],size_t *count);
/* Detailed results include full public rooms. Only join if players < capacity. */
int rh_list_details(rh_client *c,rh_room rooms[RH_LIMIT],size_t *count);
/* Format an object for the v1 X-RelayHub-Fields header or a custom transport. */
int rh_fields_json(char out[RH_FIELDS_JSON],const rh_field *fields,size_t count);
int rh_create_with_fields(rh_client *c,const char *name,unsigned capacity,const rh_field *fields,size_t count);
int rh_set_fields(rh_client *c,const rh_field *fields,size_t count);
int rh_create(rh_client *c,const char *name,unsigned capacity,int private_room);
int rh_join(rh_client *c,const char *id,const char *code);
/* Explicit recovery returns RH_OK. Opt-in rh_sync returns RH_RESUMED
   after recovery. Input sent on an uncertain connection is never replayed. */
int rh_resume(rh_client *c);
void rh_auto_resume(rh_client *c,int enabled);
int rh_sync(rh_client *c,const void *data,size_t len,rh_receive receive,void *ctx);
int rh_leave(rh_client *c);
void rh_forget(rh_client *c);
/* Optional libcurl adapter. User owns curl_global_init / curl_global_cleanup. */
typedef struct rh_https rh_https;
rh_https *rh_open(const char *url,const char *pin,const char *ca_file);
void rh_close(rh_https *h);
int rh_curl(void *,const char *,const char *,const void *,size_t,int,uint8_t *,size_t *);
#ifdef __cplusplus
}
#endif
#endif
