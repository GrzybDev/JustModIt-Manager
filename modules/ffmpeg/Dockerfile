# The image the FFmpeg module builds in, with every tool at a fixed version, so each build gives the same bytes:
#   docker build -t ffmpeg-module modules/ffmpeg
#   docker run --rm -v "$PWD/artifacts/ffmpeg:/out" ffmpeg-module
# The archives of sources.txt are downloaded, unless they lie in a folder mounted at /sources, such as the released
# archive of the sources, unpacked.
FROM ubuntu:24.04@sha256:fe81560990fae86dc4743202b2cb4d3df98d0bcf949173cecef15ce1127ef852
# The snapshot is served over HTTPS only, so the certificates come first, from the archive as it is today.
RUN apt-get update -qq && apt-get install -y -qq --no-install-recommends ca-certificates \
  && apt-get install -y -qq --no-install-recommends --update --snapshot 20261229T000000Z \
    brotli build-essential curl meson ninja-build pkg-config python3 xz-utils \
  && rm -rf /var/lib/apt/lists/*
RUN curl -fsSL --retry 5 --retry-all-errors -o /tmp/sdk.tar.gz https://github.com/WebAssembly/wasi-sdk/releases/download/wasi-sdk-35/wasi-sdk-35.0-x86_64-linux.tar.gz \
  && echo "92848e3c1e3ba924d88489232ab916af7e7ff143ae9dd5f0e437ee0ba4e88d72  /tmp/sdk.tar.gz" | sha256sum -c \
  && mkdir /opt/wasi-sdk && tar xzf /tmp/sdk.tar.gz --strip-components 1 -C /opt/wasi-sdk && rm /tmp/sdk.tar.gz
COPY . /recipe
ENTRYPOINT ["bash", "/recipe/build.sh"]
