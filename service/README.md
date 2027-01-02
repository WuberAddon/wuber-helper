# Wuber service

This Cloudflare Worker at `https://helper.wuber.io` does two things for [wuber.io](https://wuber.io):

- `POST /v1/bug` takes the bug reports of `https://wuber.io/bug/`. They are deleted after 60 days.
- `GET /v1/downloads` answers with Wuber's download count, added up from public numbers. Nothing about the visitor is read.

The Wuber Helper, which used the rest of this service, was retired in January 2027. Its lists of characters and everything stored with them were deleted. Copies of the Helper that still run get an answer, but what they send is not read and nothing is kept.
