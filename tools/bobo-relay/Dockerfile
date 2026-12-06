FROM golang:1.22-alpine AS build
WORKDIR /src
COPY go.mod ./
COPY *.go ./
RUN CGO_ENABLED=0 GOOS=linux go build -trimpath -ldflags="-s -w" -o /out/bobo-relay .

FROM alpine:3.20
RUN apk add --no-cache ca-certificates tzdata
COPY --from=build /out/bobo-relay /usr/local/bin/bobo-relay
EXPOSE 49810/tcp 49811/tcp 49811/udp 49812/udp
ENTRYPOINT ["/usr/local/bin/bobo-relay"]
CMD ["-listen", ":49810", "-udp-listen", ":49811", "-stun-listen", ":49812", "-health-listen", ":49811", "-trust-proxy"]
