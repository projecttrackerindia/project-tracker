# BEGIN pt2
__HOST__ {
	# Who asked for what, kept for investigations. Never the part after "?" (it can hold a token), and no header but the usual ones.
	log {
		format filter {
			wrap json
			fields {
				request>uri regexp \?.* ?-
				request>headers>Referer delete
				resp_headers delete
			}
		}
	}
	encode zstd gzip
	header {
		# After the answer of the app, so that each header is sent once and with this value.
		defer
		Strict-Transport-Security "max-age=63072000; includeSubDomains; preload"
		?Cross-Origin-Resource-Policy "same-origin"
		-Server
		-Via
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
