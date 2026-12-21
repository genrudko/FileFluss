/* FileFluss Windows fork — GPL-3.0-or-later.
 * Stable, narrow ABI around libnfs 6.0.2 (LGPL-2.1-or-later).
 * No OS mount, daemon, privilege escalation or process execution.
 */
#ifdef _WIN32
#ifndef WIN32
#define WIN32 1
#endif
#include <winsock2.h>
#include "win32/win32_compat.h"
#define FF_EXPORT __declspec(dllexport)
#else
#define FF_EXPORT __attribute__((visibility("default")))
#endif
#include <stdint.h>
#include <stddef.h>
#include <stdlib.h>
#include <stdio.h>
#include <string.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include "nfsc/libnfs.h"

struct ff_context { struct nfs_context *nfs; };
struct ff_stat { uint64_t size,mode,modified,inode; };

static int ff_status(int code)
{
    if(code>=0)return code;
    switch(-code){
        case ENOENT:return -10001;
        case EACCES: case EPERM:return -10002;
        case ENOSPC:return -10003;
#ifdef EDQUOT
        case EDQUOT:return -10003;
#endif
#ifdef ETIMEDOUT
        case ETIMEDOUT:return -10004;
#endif
        case EEXIST:return -10005;
#ifdef ELOOP
        case ELOOP:return -10006;
#endif
        default:return code;
    }
}
FF_EXPORT int ff_nfs_abi(void){return 1;}
/* Copy the native error before destroying its owning context. Keep the
 * original entry point for ABI-compatible updates of the native pair. */
static void ff_connect_error(char *buffer,uint32_t capacity,const char *message)
{
    if(buffer&&capacity){
        snprintf(buffer,capacity,"%s",message?message:"NFS connection failed");
        buffer[capacity-1]='\0';
    }
}
FF_EXPORT int ff_nfs_connect_ex(const char *host,const char *export_path,int version,int uid,int gid,struct ff_context **output,char *error,uint32_t error_capacity)
{
    struct ff_context *c;
    int result;
    ff_connect_error(error,error_capacity,"");
    if(!output){ff_connect_error(error,error_capacity,"Invalid NFS output pointer");return -EINVAL;}
    *output=NULL;
    if(!host||!export_path||(version!=3&&version!=4)||uid<0||gid<0){
        ff_connect_error(error,error_capacity,"Invalid NFS connection arguments");return -EINVAL;
    }
#ifdef _WIN32
    WSADATA data;
    if(WSAStartup(MAKEWORD(2,2),&data)!=0){ff_connect_error(error,error_capacity,"Winsock initialization failed");return -10004;}
#endif
    c=(struct ff_context*)calloc(1,sizeof(*c));
    if(!c){result=-ENOMEM;goto fail;}
    c->nfs=nfs_init_context();
    if(!c->nfs){result=-ENOMEM;goto fail;}
    result=nfs_set_version(c->nfs,version);
    if(result<0)goto fail;
    nfs_set_uid(c->nfs,uid);
    nfs_set_gid(c->nfs,gid);
    nfs_set_timeout(c->nfs,8000);
    nfs_set_retrans(c->nfs,0);
    nfs_set_autoreconnect(c->nfs,0);
    nfs_set_auto_traverse_mounts(c->nfs,0);
    nfs_set_dircache(c->nfs,0);
    result=nfs_mount(c->nfs,host,export_path);
    if(result<0)goto fail;
    *output=c;return 0;
fail:
    if(c&&c->nfs){
        const char *detail=nfs_get_error(c->nfs);
        ff_connect_error(error,error_capacity,detail&&*detail?detail:"NFS connection failed");
    }else{
        ff_connect_error(error,error_capacity,"Cannot allocate NFS context");
    }
    if(c){if(c->nfs)nfs_destroy_context(c->nfs);free(c);}
#ifdef _WIN32
    WSACleanup();
#endif
    return ff_status(result);
}
FF_EXPORT int ff_nfs_connect(const char *host,const char *export_path,int version,int uid,int gid,struct ff_context **output)
{
    return ff_nfs_connect_ex(host,export_path,version,uid,gid,output,NULL,0);
}
FF_EXPORT void ff_nfs_disconnect(struct ff_context *c)
{
    if(!c)return;
    nfs_destroy_context(c->nfs);free(c);
#ifdef _WIN32
    WSACleanup();
#endif
}
FF_EXPORT int ff_nfs_stat(struct ff_context *c,const char *path,struct ff_stat *output)
{
    struct nfs_stat_64 st;
    int rc=nfs_lstat64(c->nfs,path,&st);
    if(rc<0)return ff_status(rc);
    output->size=st.nfs_size;output->mode=st.nfs_mode;
    output->modified=st.nfs_mtime;output->inode=st.nfs_ino;
    return 0;
}
FF_EXPORT int ff_nfs_opendir(struct ff_context *c,const char *path,struct nfsdir **directory)
{return ff_status(nfs_opendir(c->nfs,path,directory));}
FF_EXPORT const char *ff_nfs_readdir(struct ff_context *c,struct nfsdir *directory)
{struct nfsdirent *entry=nfs_readdir(c->nfs,directory);return entry?entry->name:NULL;}
FF_EXPORT void ff_nfs_closedir(struct ff_context *c,struct nfsdir *directory)
{nfs_closedir(c->nfs,directory);}
FF_EXPORT int ff_nfs_open(struct ff_context *c,const char *path,int create,struct nfsfh **handle)
{
    int flags=create?(O_CREAT|O_EXCL|O_WRONLY|O_NOFOLLOW):(O_RDONLY|O_NOFOLLOW);
    return ff_status(nfs_open2(c->nfs,path,flags,0644,handle));
}
FF_EXPORT int ff_nfs_read(struct ff_context *c,struct nfsfh *handle,void *buffer,uint32_t count,uint64_t offset)
{return ff_status(nfs_pread(c->nfs,handle,buffer,count,offset));}
FF_EXPORT int ff_nfs_write(struct ff_context *c,struct nfsfh *handle,const void *buffer,uint32_t count,uint64_t offset)
{return ff_status(nfs_pwrite(c->nfs,handle,buffer,count,offset));}
FF_EXPORT int ff_nfs_flush(struct ff_context *c,struct nfsfh *handle)
{return ff_status(nfs_fsync(c->nfs,handle));}
FF_EXPORT int ff_nfs_close(struct ff_context *c,struct nfsfh *handle)
{return ff_status(nfs_close(c->nfs,handle));}
FF_EXPORT int ff_nfs_mkdir(struct ff_context *c,const char *path)
{return ff_status(nfs_mkdir(c->nfs,path));}
FF_EXPORT int ff_nfs_remove(struct ff_context *c,const char *path,int directory)
{return ff_status(directory?nfs_rmdir(c->nfs,path):nfs_unlink(c->nfs,path));}
FF_EXPORT int ff_nfs_rename(struct ff_context *c,const char *path,const char *destination,int replace)
{
    if(!replace){
        struct nfs_stat_64 st;
        int rc=nfs_lstat64(c->nfs,destination,&st);
        if(rc==0)return -10005;
        if(rc!=-ENOENT)return ff_status(rc);
    }
    /* NFS RENAME is atomic replacement, not RENAME_NOREPLACE. The preceding
       check protects ordinary conflicts, not concurrent writers. */
    return ff_status(nfs_rename(c->nfs,path,destination));
}
static uint64_t ff_space_bytes(uint64_t unit,uint64_t blocks)
{
    return unit&&blocks>UINT64_MAX/unit?UINT64_MAX:unit*blocks;
}
FF_EXPORT int ff_nfs_capacity(struct ff_context *c,const char *path,uint64_t *available,uint64_t *total)
{
    struct nfs_statvfs_64 sv;
    int rc=nfs_statvfs64(c->nfs,path,&sv);
    if(rc<0)return ff_status(rc);
    uint64_t unit=sv.f_frsize?sv.f_frsize:sv.f_bsize;
    *available=ff_space_bytes(unit,sv.f_bavail);
    *total=ff_space_bytes(unit,sv.f_blocks);
    return 0;
}
FF_EXPORT int ff_nfs_space(struct ff_context *c,const char *path,uint64_t *available)
{
    uint64_t total;
    return ff_nfs_capacity(c,path,available,&total);
}
