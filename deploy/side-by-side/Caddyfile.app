# BEGIN pt2
__HOST__ {
	encode zstd gzip
	header {
		Strict-Transport-Security "max-age=31536000; includeSubDomains"
		-Server
	}
	request_body {
		# Files up to 99 MB come in parts of 5 MB; a tab opened before that still sends up to 25 MB at once.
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
