# BEGIN pt2
__HOST__ {
	encode zstd gzip
	header {
		Strict-Transport-Security "max-age=31536000; includeSubDomains"
		-Server
	}
	request_body {
		max_size 30MB
	}
	@api path /api/* /hubs/* /health
	handle @api {
		reverse_proxy pt2-api:8080
	}
	handle {
		reverse_proxy pt2-app:8080
	}
}
# END pt2
