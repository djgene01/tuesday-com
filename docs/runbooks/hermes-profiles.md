# Tuesday's private Hermes service

The managed website runs a separate adapter on loopback port 18642. It uses the installed Hermes engine and dependency environment read-only. Native profiles and their credentials live under a separate restricted service account. The site only has its own bridge token. The existing Agent365 gateway, its login, tools and chat history are independent.

## Service layout

* The deployed scripts and systemd unit are under `deploy/hermes`. Use LF line endings. Install the Python script and executable launcher under `/opt/tuesday-hermes` and the unit under `/etc/systemd/system`. The service runs as the dedicated system user `tuesday-hermes`. Review the read-only bind paths if the engine moves.
* In `/etc/tuesday-hermes.env` set `HERMES_ENGINE` to the installed source directory and `HERMES_PYTHON` to its committed virtual environment's Python. Set `HERMES_INSTALL_STATE_DIR=/opt/tuesday-hermes/runtime` and `HERMES_DISABLE_LAZY_INSTALLS=1`. The runtime folder holds a copy of the installed dependency facts and a symlink to its environments directory. Check paths again after Hermes updates. The tested engine was 0.23.6.
* Use a private `/var/lib/tuesday-hermes` owned by the service user. The file `bridge.key` holds a random 32-byte hex token. The website reads the matching `token` and the company's UUID in `tenant` from `hermes.json` inside its private single-host data directory. Keep the file readable only by the administrator and the site. This adapter serves one company. Use a separate service, credentials, port and data directory for any additional tenant.
* The service uses the native Hermes profile manager. Each profile name is derived from a company and user scope plus the agent name. It stores the configured model in `config.yaml`, the role in `SOUL.md` and the saved revision in `tuesday.json`. The caller cannot specify arbitrary profile paths, commands or provider URLs.
* The service writes `nous.key` after a successful administrator test. The site writes an activation marker alongside `hermes.json`. To stop paid runs, disable the provider key in Nous, remove the activation marker and retire the server key. Review scheduled work before reconnecting. Protect backups of profile files, secrets, logs, requests and the portal database. Hermes can retain diagnostics on failed requests.

## Private ChatGPT sessions

Install `bridge.py` and `tuesday_codex.py` together in the launcher directory. Deploy the bridge before updating the portal. Run `subscription_test.py` from the same directory with the service interpreter, environment and read-only binds in a disposable private network namespace before changing engine versions. It exercises device authentication helpers with synthetic grants, the native credential store, model routing, permissions and disconnect. Hermes internal helper signatures may change.

The portal sends a server-derived company/user scope and marks admin requests. Keep the bearer token private. A separate process uses a private Hermes home at `subscriptions/<scope>` for login and token refresh. Protect this directory like a password and exclude it from routine exports. The site keeps only a per-user readiness marker and a short-lived browser correlation cookie. The browser sees the temporary device code. No OAuth grant passes through Tuesday. A pending sign-in expires within 15 minutes or ends on service restart. A subsequent start clears incomplete state.

The model list is captured at sign-in using the account catalogue with a fallback to the installed Hermes defaults. Reconnect to reload it. A saved sign-in does not guarantee available usage or current model access. One subscription draft runs at a time per user. The company Hermes pause applies to both providers. Deactivating Nous alone leaves personal connections independent.

## Verification

1. Check `systemctl is-active tuesday-hermes` and the site's `/health/ready`. An unauthenticated request to the loopback service's `/v1/agents` should return 401. The adapter has no public route.
2. Create an isolated test profile with the instruction “Answer in plain English” and select a listed model. Change the model and confirm that reopening the profile after restarting the service shows the new choice. A different user must have a separate list.
3. Run `offline_test.py` with the service's interpreter, home, environment and read-only binds, setting `HERMES_HOME` to that test profile and using a private network namespace. The test runs the real Hermes agent against a local streaming fixture and checks the model, role instructions and empty tool surface. Use a disposable profile because the engine may write session files.
4. After billing is enabled, use a synthetic brief to check the chosen model, review queue and approval path. Verify that the resulting draft contains no unintended context before using company information.

## Codex image generation

Install the matching `bridge.py` alongside `tuesday_codex.py`. The managed environment needs Pillow and the Hermes `plugins.image_gen.openai-codex` provider. Run `image_test.py` in the isolated test environment described above whenever upgrading Hermes. It checks the installed plugin’s size mapping and request signature with an offline response fixture. No live account is required for the test.

The private loopback adapter accepts authenticated personal requests at `POST /v1/images`. It uses the owner’s isolated Codex grant and the native text-to-image provider, with no file, URL, arbitrary tool or provider inputs. Image and text requests share the per-owner subscription lock. The bridge re-encodes the pixels to strip metadata and limits the returned image to 3 MB.

Apply the additive `MarketingVisuals` migration on PostgreSQL. Single-host SQLite adds the table at startup. Include the database in storage monitoring and backups. It contains private prompts, generated images and separate copies attached to marketing drafts. The worker rechecks membership and provider availability and marks interrupted jobs failed after ten minutes without replaying them.
