# Put the demo online

The demo is GST Deck with a made-up firm, for showing it to people. It runs on [Render](https://render.com), on the free plan.
**Real client data stays on the office PC.** Nobody can upload a file to the demo.

## What you need

- A new password for the demo, with at least 12 characters, that you use nowhere else. Everyone you show the demo to gets it. Nobody can sign in until you set it.
- The GitHub account that owns this repository.
- No card. Render says that [its free resources need no payment](https://render.com/docs/your-first-deploy), but [a user reports](https://feedback.render.com/features/p/allow-free-web-services-without-credit-card-verification) that it asked for a card all the same. If that happens, see [If something is wrong](#if-something-is-wrong).

## Steps

1. Open <https://dashboard.render.com/register> and sign up with **GitHub**.
2. Choose **+ New**, then **Blueprint**.
3. Find `gst-deck` and choose **Connect**. If it is not in the list, let Render see it: on the GitHub page that opens, choose **Only select repositories** and then `gst-deck`.
4. Fill in the page:

   | Field | Value |
   |---|---|
   | Blueprint name | `gst-deck-demo` |
   | Branch | `claude/blissful-franklin-lztngc` |
   | Blueprint path | `render.yaml` |
   | `DEMO_PASSWORD` | your new password |

5. Check that it lists one web service, `gst-deck-demo`, on the **Free** plan. If it shows a price, stop. Then choose **Deploy Blueprint**.
6. Open the service and wait until it says **Live**. The first time takes several minutes.
7. Open its address, shown at the top. It looks like `https://gst-deck-demo.onrender.com`. Render adds letters if that name is taken.

## Sign in to the demo

Choose **Staff**, **Reviewer** or **Admin**, and enter your `DEMO_PASSWORD`. All three have the same password.

- The buttons at the top of every page change the role without a new sign-in.
- On the status board, **New here? Try one of these** leads to six things to try: sales to do from the start, a GSTR-1 to approve, a file to download, purchases to do from the start, differences to decide and purchases to approve.
- **Start over** puts the made-up data back for everyone who has the demo open.

Send people the link and the password in two separate messages.

## Every setting

`render.yaml` sets all of these except the first two and the last.

| Setting | Value |
|---|---|
| Repository | `jayeshc414/gst-deck` |
| Branch | `claude/blissful-franklin-lztngc` |
| Service type | Web service |
| Runtime, or Language | Docker, with the `Dockerfile` in the main folder |
| Plan, or Compute, or Instance type | **Free** |
| Region | Singapore, the nearest one to India |
| Health check path | `/health` |
| Auto-deploy | After CI checks pass |
| Environment variable `DEMO_PASSWORD` | your password, kept by Render and never in this repository |

Nothing else is needed: no disk, no database, no certificate. The `Dockerfile` switches the demo on with `DEMO=true`, and Render sets `PORT` itself.

**The other way, without a Blueprint:** choose **+ New**, then **Web Service**, connect the same repository and enter the values of this table by hand. The health check path is under **Advanced**.

## What the free plan means

These limits are from [Render's page on the free plan](https://render.com/docs/free).

- **It sleeps** after 15 minutes without a visitor. The next visit wakes it, which takes about a minute. Open it yourself shortly before you show it to someone.
- **It forgets.** After every sleep, restart or new version, the made-up data is back at its start and everyone signs in again.
- **750 free hours a month** for all your free services together. One service fits into that, even if an open page keeps it awake all month.
- **Without a card, nothing can be charged.** If a monthly limit is reached, Render stops the demo until the next month.
- It is small: enough for a few people at a time.

## Later

| To | Do this on Render |
|---|---|
| Change the password | Open the service, then **Environment**, change `DEMO_PASSWORD` and choose **Save and deploy**. Everyone has to sign in again |
| Get a new version | Nothing. Each push to the branch goes online by itself after all tests on GitHub pass |
| Take the demo offline | Open the service, then **Settings**, and suspend or delete it |

## If something is wrong

| You see | Do this |
|---|---|
| "The demo has no password yet" | `DEMO_PASSWORD` is missing, has fewer than 12 characters, or repeats the same few. Set a better one under **Environment** |
| "Too many wrong tries" | Wait 10 minutes. After 5 wrong tries a visitor has to wait; other visitors can still sign in |
| The first page takes long | The demo was asleep. Wait a minute |
| Render asks for a card | Use the other way, without a Blueprint. If that asks too, stop. With a card, use above the free limits can cost money |
| Render refuses the region | In `render.yaml`, change `singapore` to another [region](https://render.com/docs/regions), such as `frankfurt` |
| The deploy failed | Open **Logs** and look at the last lines |

## What was checked

- The same container was built and run with the limits of the free plan: a tenth of a processor and 512 MB. It answered after about 8 seconds. A month of sales was then done in it, from the import to the recorded filing, and it used about 135 MB. `tools/check-demo.sh` repeats the start and a few downloads, and GitHub runs it on every push.
- A browser went through the demo in all three roles, on a computer screen and a phone screen.

Not checked, because it needs your account: **Render itself**. The names of its buttons come from its documents on 1 January 2027 and may differ a little. Those documents list Singapore as a region, but do not say that free services can run there.

## How the demo differs from the office app

- It has its own new folder at every start and ignores the `DataFolder` setting, so it can never open a firm's data.
- It stands on 17 November 2026, because the made-up month belongs to that day.
- Uploads, backups, new users, password changes, rules files, the first-setup page and the office certificate are switched off.
- A wrong password locks no account, because everyone shares the accounts. The visitor who guesses has to wait.
- Search engines are asked to leave it out.
