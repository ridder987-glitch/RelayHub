#pragma once
/* Local placeholders. Obtain a server-owner export for deployment. */
#define RH_SERVER_URL "https://example.invalid:41648"
#define RH_SERVER_PIN "sha256//REPLACE_WITH_BASE64_SPKI_DIGEST"
#ifdef __3DS__
#define RH_CA_FILE "romfs:/relayhub.pem"
#else
#define RH_CA_FILE "relayhub.pem"
#endif
#define RH_GAME "sample"
#define RH_VERSION 1
