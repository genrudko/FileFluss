FROM python@sha256:64259673bf7dc32a42821929e59682f6cfda0341f0a5345af35d209db236940e
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends samba nfs-ganesha nfs-ganesha-mem rpcbind && rm -rf /var/lib/apt/lists/*
RUN useradd -M -s /usr/sbin/nologin fftest && mkdir -p /srv/fixture /srv/encrypted /run/samba /run/rpcbind /var/run/ganesha && chown fftest:fftest /srv/fixture /srv/encrypted && printf '%s\n%s\n' 'FileFluss-fixture-only-2026' 'FileFluss-fixture-only-2026' | smbpasswd -s -a fftest
COPY smb.conf /etc/samba/smb.conf
COPY ganesha.conf /etc/ganesha/ganesha.conf
RUN testparm -s /etc/samba/smb.conf
