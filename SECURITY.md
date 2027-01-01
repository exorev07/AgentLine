# Security

AgentLine runs on your own computer, reads the state files its hook writes (and terminal titles,
or herdr's and Orca's own lists of their terminals, to switch to a session), changes only its own entries in the agents' hook settings, and makes one network call (the Windows app's daily update
check, which you can turn off; the Linux app makes none). It never reads an agent's
credentials, cookies or transcripts. If you find a way it falls short of that, or any other
security problem, please tell me privately.

## Reporting a problem

Use GitHub's private reporting: the repository's **Security** tab >
[**Report a vulnerability**](https://github.com/exorev07/AgentLine/security/advisories/new).
Only you and the maintainer see the report.

Please don't open a public issue for a security problem. Say what you found, how to reproduce
it, and the AgentLine version and your system (Windows version, or Linux distribution). I'll
reply as soon as I can and credit you in the release notes unless you'd rather not be named.

## Supported versions

Fixes go into the latest release. On Windows, AgentLine checks for updates once a
day and tells you when a new version is out; on Linux, watch the repository's releases.
