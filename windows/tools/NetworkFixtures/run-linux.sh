#!/bin/sh
# Private disposable fixture; no host mounts, no published ports or privileged containers.
set -eu
cd "$(dirname "$0")/../../.."
: "${FILEFLUSS_DOTNET:=dotnet}"
: "${FILEFLUSS_NFS_NATIVE_DIR:?Path to the verified installed Linux NFS libraries is required}"
prefix=ff-network-test-$$
net="$prefix-net"; img=filefluss-protocol-fixture:local
scratch=windows/artifacts/network-fixtures
mkdir -p "$scratch"
"$FILEFLUSS_DOTNET" build windows/src/FileFluss.Core.Tests/FileFluss.Core.Tests.csproj -c Release --nologo -v minimal
out=windows/src/FileFluss.Core.Tests/bin/Release/net10.0
cp "$FILEFLUSS_NFS_NATIVE_DIR/libfilefluss_nfs.so" "$FILEFLUSS_NFS_NATIVE_DIR/libnfs.so.16.2.0" "$out/"
docker build --pull=false --tag "$img" windows/tools/NetworkFixtures > "$scratch/build.log" 2>&1 || { tail -60 "$scratch/build.log"; exit 1; }
for n in smb2 smb3 nfs; do if docker inspect "$prefix-$n" >/dev/null 2>&1; then echo "Fixture name already in use: $prefix-$n"; exit 1; fi; done
if docker network inspect "$net" >/dev/null 2>&1; then echo 'Fixture network already exists'; exit 1; fi
cleanup() { for n in smb2 smb3 nfs; do if docker inspect "$prefix-$n" >/dev/null 2>&1; then docker logs "$prefix-$n" > "$scratch/$n.log" 2>&1 || true; docker rm -f "$prefix-$n" >/dev/null 2>&1 || true; fi; done; docker network rm "$net" >/dev/null 2>&1 || true; }
docker network create --internal --label project=filefluss --label purpose=disposable-protocol-test "$net" >/dev/null
trap cleanup EXIT INT TERM
docker run -d --name "$prefix-smb2" --network "$net" --security-opt no-new-privileges --label project=filefluss "$img" smbd --foreground --no-process-group --option='server max protocol=SMB2_10' >/dev/null
docker run -d --name "$prefix-smb3" --network "$net" --security-opt no-new-privileges --label project=filefluss "$img" smbd --foreground --no-process-group >/dev/null
docker run -d --name "$prefix-nfs" --network "$net" --security-opt no-new-privileges --init --label project=filefluss "$img" sh -c 'rpcbind -f -w & exec ganesha.nfsd -F -L /dev/stdout -f /etc/ganesha/ganesha.conf' >/dev/null
host() { docker inspect --format '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$prefix-$1"; }
export FILEFLUSS_TEST_SMB2_HOST="$(host smb2)" FILEFLUSS_TEST_SMB3_HOST="$(host smb3)" FILEFLUSS_TEST_NFS_HOST="$(host nfs)" FILEFLUSS_NETWORK_FIXTURE=1
python3 - <<'PY'
import os,socket,time
for env,port in [('FILEFLUSS_TEST_SMB2_HOST',445),('FILEFLUSS_TEST_SMB3_HOST',445),('FILEFLUSS_TEST_NFS_HOST',2049),('FILEFLUSS_TEST_NFS_HOST',111)]:
 h=os.environ[env]
 for i in range(80):
  try:
   with socket.create_connection((h,port),timeout=.5):pass
   print('Fixture reachable:',env,port);break
  except OSError:time.sleep(.25)
 else: raise SystemExit('Fixture unavailable: '+env+':'+str(port))
PY
set +e
"$FILEFLUSS_DOTNET" test windows/src/FileFluss.Core.Tests/FileFluss.Core.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~NetworkShareFixtureTests' --nologo -v normal > "$scratch/protocol-tests.log" 2>&1
rc=$?
set -e
tail -100 "$scratch/protocol-tests.log"
exit "$rc"
