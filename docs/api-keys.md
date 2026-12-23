# Your own API keys

ReelCabin ships with no keys. Both services below are free for personal use, and each person using the app gets their own
key, which is stored only in that PC's settings file and never leaves it except in requests to the service. Either key
on its own is enough.

While no key is saved, the app opens its guide at the **API keys** page, in a window of its own in the middle of the app.
That page walks through the steps below and has a box for each key. The guide's sidebar covers the rest of the app too:
folders, browsing, matching, players, sharing and settings. You can move and resize the window and keep using the app
beside it. **Skip for now** closes it until the next launch, and **Don't remind me again** keeps it from opening by
itself. **Guide**, at the bottom of the sidebar, opens it again, and **Key guide** in **Settings** opens it at the keys.

| Keys | Titles, posters and episodes from | Ratings shown |
| --- | --- | --- |
| TMDB only | TMDB, with episode stills and descriptions | TMDB's |
| OMDb only | OMDb: no episode stills, and a show's episode descriptions are fetched when you open it | IMDb's |
| Both | TMDB. OMDb finds titles while TMDB's request limit is used up or its key is rejected | Both on title pages and cards. **Show TMDB first** sets their order. |

**Settings > Sources** says under each key what it adds to the ones you have.

**TMDB key** (for identification, posters, descriptions and online search):

1. Make a free account at [themoviedb.org](https://www.themoviedb.org/signup) and sign in.
2. Open [Settings > API](https://www.themoviedb.org/settings/api) and request a key for personal use. Pick **Developer** and
   fill in the short form.
3. Copy the **API Key** (or the **API Read Access Token**, which works too) into ReelCabin under **Settings > Sources > TMDB key** and press **Save**.

**OMDb key** (for IMDb ratings, or for everything when there is no TMDB key):

1. Go to the [OMDb key page](https://www.omdbapi.com/apikey.aspx), choose **FREE** (1,000 requests a day) and enter your email.
2. OMDb emails you the key. If ReelCabin or OMDb says "Invalid API key" right away, open the activation link in that email first.
3. Paste the key into **Settings > Sources > OMDb key** and press **Save**.

The status bar says "No TMDB or OMDb key" or "OMDb key rejected" when a key is absent or wrong. Someone watching through your
[shared library](../README.md#share) uses your keys and needs none of their own.
