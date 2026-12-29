# ClamAV with its signatures inside, behind a small front that only the app's own server may call.
# The program is pinned. The signatures come from ClamAV's own daily image, then freshclam adds whatever is newer.
ARG HUB=docker.io
ARG CLAMAV=clamav/clamav:1.5.5_base@sha256:ee425afd8686954aa1cb6588d92d38ede7b26323e8a1c16b4a9fa1d05032463a
FROM ${HUB}/library/golang:1.26-alpine@sha256:4d2cf55d41880773be5cf6ad35fbdd53d3555d44e476a7892594482eac973bbe AS front
WORKDIR /src
COPY go.mod *.go ./
RUN go vet . && go test . && CGO_ENABLED=0 go build -trimpath -ldflags='-s -w' -o /scanner .

FROM ${HUB}/clamav/clamav:1.5 AS signatures
# ClamAV's download servers sometimes refuse shared cloud addresses. The image's own signatures are at most a day or so old, so that is no reason to stop.
RUN timeout 300 freshclam --stdout --user=clamav || echo "freshclam could not add anything newer; using the signatures of the image"
RUN rm -f /var/lib/clamav/freshclam.dat

FROM ${HUB}/${CLAMAV}
COPY --from=signatures --chown=root:root /var/lib/clamav /var/lib/clamav
COPY clamd.conf /etc/clamav/clamd.conf
COPY --from=front /scanner /usr/local/bin/scanner
USER clamav
EXPOSE 8080
ENTRYPOINT ["/usr/local/bin/scanner"]
