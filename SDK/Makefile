# devkitPro MSYS2 shell. The default builds the cursor sample.
ifeq ($(strip $(DEVKITARM)),)
$(error Set DEVKITARM and DEVKITPRO from your devkitPro environment)
endif
include $(DEVKITARM)/3ds_rules
.DEFAULT_GOAL := all
ARCH := -march=armv6k -mtune=mpcore -mfloat-abi=hard -mtp=soft
CFLAGS := -std=gnu11 -O2 -Wall -Wextra $(ARCH) -D__3DS__ -DARM11 -D_DEFAULT_SOURCE -Iinclude -Isample -I$(CTRULIB)/include -I$(DEVKITPRO)/portlibs/3ds/include
LIBS := -L$(DEVKITPRO)/portlibs/3ds/lib -L$(CTRULIB)/lib
CURL_LIBS ?= -lcurl -lmbedtls -lmbedx509 -lmbedcrypto -lz
SRC := source/relayhub.c source/https.c sample/main.c
.PHONY: all
all: cursor.3dsx
cursor.elf: $(SRC) include/relayhub_config.h include/relayhub.h sample/motion.h
	$(CC) $(CFLAGS) $(SRC) -specs=3dsx.specs $(LIBS) $(CURL_LIBS) -lctru -lm -o $@
cursor.3dsx: cursor.elf romfs/relayhub.pem
	3dsxtool cursor.elf cursor.3dsx --romfs=romfs
