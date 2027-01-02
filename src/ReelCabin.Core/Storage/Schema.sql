-- Schema for a new database. Applied once by LibraryDatabase when PRAGMA user_version is 0. An older
-- database is migrated step by step there instead.
-- Timestamps are ISO 8601 text. Booleans are 0/1 integers.
-- Tables whose ids leave the database (the API, Activity links, a phone's downloads) use AUTOINCREMENT, so a deleted
-- id is never given to something else.

CREATE TABLE folders (
    id       INTEGER PRIMARY KEY AUTOINCREMENT,
    path     TEXT    NOT NULL UNIQUE,
    enabled  INTEGER NOT NULL DEFAULT 1,
    added_at TEXT    NOT NULL
);

CREATE TABLE files (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    folder_id   INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    rel_path    TEXT    NOT NULL,
    size        INTEGER NOT NULL,
    mtime       INTEGER NOT NULL,
    duration_s  REAL,
    first_seen  TEXT    NOT NULL,
    missing     INTEGER NOT NULL DEFAULT 0,
    parsed_json TEXT    NOT NULL,
    status      TEXT    NOT NULL DEFAULT 'pending'
                CHECK (status IN ('pending', 'matched', 'review', 'offline', 'not_media')),
    tags        TEXT,   -- what the file's own tags say, as JSON (Probing.FileTags). Null until ffprobe read it
    -- What set the file aside, with status not_media. 1: a scan, as a trailer or another extra. 2: the mark on its folder
    -- (folder_contents). 3: a scan, by a name only a camera or phone gives. 0: it was set aside and added back, so no scan
    -- does it again. NULL: none of these.
    extra       INTEGER,
    other       INTEGER NOT NULL DEFAULT 0, -- 1 on a file set aside: it is listed on the Other media page
    UNIQUE (folder_id, rel_path)
);
CREATE INDEX ix_files_status ON files(status);

-- What is in a folder of the library, where it is not movies and shows. It goes for the folders inside too, and the mark
-- nearest to a file counts. 'titles' takes a folder out of a marked one.
CREATE TABLE folder_contents (
    folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    rel_path  TEXT    NOT NULL COLLATE NOCASE, -- below the library folder. Empty is the library folder itself
    contents  TEXT    NOT NULL CHECK (contents IN ('titles', 'other', 'ignored')),
    PRIMARY KEY (folder_id, rel_path)
);

-- Every title the app keeps: in the library (it has a file row), archived, saved, or in a collection. A title nothing
-- keeps is deleted (TitleStore.DeleteUnkept).
CREATE TABLE titles (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    tmdb_id     INTEGER,
    kind        TEXT    NOT NULL,
    name        TEXT    NOT NULL,
    year        INTEGER,
    end_year    INTEGER,
    overview    TEXT,
    rating      REAL,
    poster_path TEXT,
    fetched_at  TEXT,
    facts       TEXT,   -- genres and people as JSON. Null until fetched
    -- rating is the one shown first and rating_source ('tmdb' or 'imdb') says whose it is. Both values are kept.
    -- A tmdb_id below zero is an IMDb title read from OMDb: tt0944947 is -944947.
    tmdb_rating   REAL,
    imdb_rating   REAL,
    rating_source TEXT,
    -- A picture found beside or inside the title's files (Metadata.FilePosters), shown when it has no other poster.
    file_poster   TEXT,
    -- When the title was moved to the Archive. Null: not archived.
    archived_at   TEXT
);
CREATE UNIQUE INDEX ux_titles_tmdb ON titles(kind, tmdb_id) WHERE tmdb_id IS NOT NULL;

CREATE TABLE episodes (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    title_id    INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    season      INTEGER NOT NULL,
    number      INTEGER NOT NULL,
    name        TEXT,
    runtime_min INTEGER,
    air_date    TEXT,
    UNIQUE (title_id, season, number)
);

CREATE TABLE file_titles (
    file_id    INTEGER NOT NULL REFERENCES files(id)  ON DELETE CASCADE,
    title_id   INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    confidence REAL    NOT NULL,
    source     TEXT    NOT NULL CHECK (source IN ('auto', 'id_tag', 'user', 'rule')),
    PRIMARY KEY (file_id, title_id)
);
CREATE INDEX ix_file_titles_title ON file_titles(title_id);

-- part: the file is that part of the episode (a film in four files). NULL for a file that holds it whole.
CREATE TABLE file_episodes (
    file_id    INTEGER NOT NULL REFERENCES files(id)    ON DELETE CASCADE,
    episode_id INTEGER NOT NULL REFERENCES episodes(id) ON DELETE CASCADE,
    part       INTEGER,
    PRIMARY KEY (file_id, episode_id)
);
CREATE INDEX ix_file_episodes_episode ON file_episodes(episode_id);

CREATE TABLE match_rules (
    folder_id    INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    show_folder  TEXT    NOT NULL DEFAULT '',
    parsed_title TEXT    NOT NULL,
    title_id     INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    PRIMARY KEY (folder_id, show_folder, parsed_title)
);
CREATE INDEX ix_match_rules_title ON match_rules(title_id);

-- The accounts that can sign in. Row 1 is the owner, the person at this PC: no sign-in locally, and a password only
-- if they want to sign in from another PC. all_folders = 0 limits the account to its user_folders rows.
-- can_download = 0 lets the account's devices stream files and nothing more.
CREATE TABLE users (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    name          TEXT    NOT NULL UNIQUE COLLATE NOCASE,
    password_hash TEXT,
    role          TEXT    NOT NULL CHECK (role IN ('owner', 'viewer')),
    disabled      INTEGER NOT NULL DEFAULT 0,
    all_folders   INTEGER NOT NULL DEFAULT 1,
    created_at    TEXT    NOT NULL,
    last_seen     TEXT,
    can_download  INTEGER NOT NULL DEFAULT 1
);
INSERT INTO users(id, name, role, created_at) VALUES (1, 'Admin', 'owner', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

CREATE TABLE user_folders (
    user_id   INTEGER NOT NULL REFERENCES users(id)   ON DELETE CASCADE,
    folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
    PRIMARY KEY (user_id, folder_id)
);
CREATE INDEX ix_user_folders_folder ON user_folders(folder_id);

CREATE TABLE devices (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id      INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    name         TEXT    NOT NULL,
    token_hash   TEXT    NOT NULL UNIQUE,
    created_at   TEXT    NOT NULL,
    last_seen    TEXT,
    last_address TEXT
);
CREATE INDEX ix_devices_user ON devices(user_id);

CREATE TABLE invites (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id    INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    code_hash  TEXT    NOT NULL UNIQUE,
    created_at TEXT    NOT NULL,
    expires_at TEXT    NOT NULL,
    used_at    TEXT
);
CREATE INDEX ix_invites_user ON invites(user_id);

-- The log outlives the account it names, so removing an account clears user_id instead of the rows.
CREATE TABLE sharing_log (
    id      INTEGER PRIMARY KEY AUTOINCREMENT,
    at      TEXT    NOT NULL,
    user_id INTEGER REFERENCES users(id) ON DELETE SET NULL,
    kind    TEXT    NOT NULL,
    detail  TEXT    NOT NULL
);

-- Reports from several devices settle field by field. updated_at is when the position was last stated, watched_at when
-- the watched flag was, duration_at when a duration was known, unwatched_at the newest unwatch. NULL: never stated.
CREATE TABLE progress (
    user_id     INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    file_id     INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
    position_s  REAL    NOT NULL DEFAULT 0,
    duration_s  REAL    NOT NULL DEFAULT 0,
    watched     INTEGER NOT NULL DEFAULT 0,
    last_played TEXT,
    updated_at  TEXT,
    watched_at  TEXT,
    duration_at TEXT,
    unwatched_at TEXT,
    PRIMARY KEY (user_id, file_id)
);
CREATE INDEX ix_progress_last_played ON progress(last_played);
CREATE INDEX ix_progress_file ON progress(file_id);

-- Watch history, kept per account after the files go. title_watched: a movie watched, or a show marked watched as a
-- whole (a play after watched_at puts the show back on Continue watching). episode_watched: an episode watched.
-- via_file_id is the file a mark came from, while that file exists. A show's own mark has none.
CREATE TABLE title_watched (
    user_id     INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
    title_id    INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    watched_at  TEXT    NOT NULL,
    via_file_id INTEGER REFERENCES files(id) ON DELETE SET NULL,
    PRIMARY KEY (user_id, title_id)
);
CREATE INDEX ix_title_watched_title ON title_watched(title_id);
CREATE INDEX ix_title_watched_file ON title_watched(via_file_id);

CREATE TABLE episode_watched (
    user_id     INTEGER NOT NULL REFERENCES users(id)    ON DELETE CASCADE,
    episode_id  INTEGER NOT NULL REFERENCES episodes(id) ON DELETE CASCADE,
    watched_at  TEXT    NOT NULL,
    via_file_id INTEGER REFERENCES files(id) ON DELETE SET NULL,
    PRIMARY KEY (user_id, episode_id)
);
CREATE INDEX ix_episode_watched_episode ON episode_watched(episode_id);
CREATE INDEX ix_episode_watched_file ON episode_watched(via_file_id);

-- A title the user removed from Recently added. added_at is the date added the title showed then: the title comes
-- back once a file of it is added after that.
CREATE TABLE recent_dismissed (
    user_id  INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
    title_id INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    added_at TEXT    NOT NULL,
    PRIMARY KEY (user_id, title_id)
);
CREATE INDEX ix_recent_dismissed_title ON recent_dismissed(title_id);

-- A title the account removed from Continue watching. played_at is the play the list showed then: the title comes back
-- once it is played after that.
CREATE TABLE continue_dismissed (
    user_id   INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
    title_id  INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    played_at TEXT    NOT NULL,
    PRIMARY KEY (user_id, title_id)
);
CREATE INDEX ix_continue_dismissed_title ON continue_dismissed(title_id);

-- What the person at this PC set over the scanned files (OverrideStore): a display name, a hide, a title's poster. A
-- row that says none of them is deleted. poster_path is another TMDB image, or a picture copied into the app's data
-- (see CustomPosters).
CREATE TABLE title_overrides (
    title_id     INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
    display_name TEXT,
    hidden       INTEGER NOT NULL DEFAULT 0,
    poster_path  TEXT
);

CREATE TABLE season_overrides (
    title_id     INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    season       INTEGER NOT NULL,
    display_name TEXT,
    hidden       INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (title_id, season)
);

CREATE TABLE episode_overrides (
    episode_id   INTEGER PRIMARY KEY REFERENCES episodes(id) ON DELETE CASCADE,
    display_name TEXT,
    hidden       INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE file_overrides (
    file_id      INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
    display_name TEXT,
    hidden       INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE folder_overrides (
    folder_id    INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE,
    display_name TEXT,
    hidden       INTEGER NOT NULL DEFAULT 0
);

-- Per-title audio and subtitle overrides. A row exists only when at least one of the two is set.
CREATE TABLE title_tracks (
    title_id       INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
    audio_language TEXT,
    subtitles      TEXT
);

CREATE TABLE review_candidates (
    file_id INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
    tmdb_id INTEGER NOT NULL,
    kind    TEXT    NOT NULL,
    name    TEXT    NOT NULL,
    year    INTEGER,
    score   REAL    NOT NULL,
    PRIMARY KEY (file_id, kind, tmdb_id)
);

-- Small key/value facts about the stored data, such as the parser version the stored parses come from.
CREATE TABLE meta (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

-- What the metadata sources answered. The 'library' scope holds titles that are in the library and is never pruned.
-- The 'search' scope holds titles only looked at through search and expires after a day. json is the stored
-- TitleDetails or SeasonDetails; imdb_fetched_at is when the IMDb rating in it was fetched, null if it has none.
CREATE TABLE title_cache (
    scope           TEXT    NOT NULL CHECK (scope IN ('library', 'search')),
    kind            TEXT    NOT NULL,
    tmdb_id         INTEGER NOT NULL,
    json            TEXT    NOT NULL,
    fetched_at      TEXT    NOT NULL,
    imdb_fetched_at TEXT,
    PRIMARY KEY (scope, kind, tmdb_id)
);

CREATE TABLE season_cache (
    scope           TEXT    NOT NULL CHECK (scope IN ('library', 'search')),
    tmdb_id         INTEGER NOT NULL,
    season          INTEGER NOT NULL,
    json            TEXT    NOT NULL,
    fetched_at      TEXT    NOT NULL,
    imdb_fetched_at TEXT,
    PRIMARY KEY (scope, tmdb_id, season)
);

-- A show's season names in every language and its alternative episode orders (ShowNumbering), read only for files
-- numbered differently from the show's seasons. tmdb_id is the show's TMDB id.
CREATE TABLE numbering_cache (
    tmdb_id    INTEGER PRIMARY KEY,
    json       TEXT    NOT NULL,
    fetched_at TEXT    NOT NULL
);

-- An episode rating the user typed in place of a source's own. show_id is the show's TMDB id.
CREATE TABLE episode_ratings (
    show_id INTEGER NOT NULL,
    season  INTEGER NOT NULL,
    episode INTEGER NOT NULL,
    source  INTEGER NOT NULL,
    rating  REAL    NOT NULL CHECK (rating BETWEEN 0 AND 10),
    PRIMARY KEY (show_id, season, episode, source)
);

-- One row per request sent to a metadata service, so the hourly and daily limits survive a restart.
CREATE TABLE api_usage (
    id      INTEGER PRIMARY KEY AUTOINCREMENT,
    service TEXT    NOT NULL,
    at      TEXT    NOT NULL
);
CREATE INDEX ix_api_usage_service_at ON api_usage(service, at);

CREATE TABLE recent_searches (
    query     TEXT PRIMARY KEY COLLATE NOCASE,
    last_used TEXT NOT NULL
);

-- Named groups of titles, one account's own, shown as folders on its Collections page. They live only here: no file moves.
CREATE TABLE collections (
    id       INTEGER PRIMARY KEY AUTOINCREMENT,
    name     TEXT    NOT NULL,
    position INTEGER NOT NULL DEFAULT 0, -- its place among the collections. Equal places go by name
    poster_path TEXT, -- a picture from this PC kept as its tile ("/customposter….png"). Null shows its titles' posters
    color    TEXT, -- its folder's colour: "#RRGGBB", or "theme" for the theme's own. Null takes the app's setting
    blur     INTEGER, -- the blur of its picture, 0 to 100. Null takes the app's setting
    user_id  INTEGER REFERENCES users(id) ON DELETE CASCADE, -- whose it is. Always set, and nullable only because SQLite can't add it otherwise
    revision INTEGER NOT NULL DEFAULT 1, -- counts changes of its name and titles, so an edit made on an older state is noticed
    name_revision INTEGER NOT NULL DEFAULT 1, -- the revision its name is from
    filter   TEXT -- JSON of the filter whose matches are in it too. Null holds only what was added by hand
);
CREATE INDEX ix_collections_user ON collections(user_id);

-- A title can be in several collections: a library title, a saved one or an archived one. position is its place in
-- the collection. Equal places go newest first.
CREATE TABLE collection_titles (
    collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    title_id      INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    position      INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (collection_id, title_id)
);
CREATE INDEX ix_collection_titles_title ON collection_titles(title_id);

-- What was done by hand to a title that is in a collection through its filter: dragged to a place, or taken out. What
-- matches is worked out on each read. Unlike collection_titles, a row here does not keep a title from being deleted.
CREATE TABLE collection_matches (
    collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    title_id      INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    position      INTEGER, -- among the places in collection_titles. Null goes after them, newest first
    left_out      INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (collection_id, title_id)
);
CREATE INDEX ix_collection_matches_title ON collection_matches(title_id);

-- The custom order of the Movies and Shows pages: a title's place among the titles of its kind. A title with no row
-- has not been placed yet and goes before the placed ones, newest first.
CREATE TABLE title_order (
    title_id INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
    position INTEGER NOT NULL
);

-- Titles an account saved for later, in the library or not. Their details are in the 'library' cache scope.
CREATE TABLE watchlist (
    user_id  INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    title_id INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
    added_at TEXT    NOT NULL,
    PRIMARY KEY (user_id, title_id)
);
CREATE INDEX ix_watchlist_title ON watchlist(title_id);

-- The TMDB id found for a title keyed by its IMDb number (a tmdb_id below zero in the other tables).
CREATE TABLE title_ids (
    kind    TEXT    NOT NULL,
    key     INTEGER NOT NULL,
    tmdb_id INTEGER,
    PRIMARY KEY (kind, key)
);
CREATE INDEX ix_title_ids_tmdb ON title_ids(kind, tmdb_id);

-- What a source other than the one a title is read from answered for it, kept 30 days so it is not asked again.
CREATE TABLE source_answers (
    kind       TEXT    NOT NULL,
    key        INTEGER NOT NULL,
    source     TEXT    NOT NULL,
    json       TEXT    NOT NULL,
    fetched_at TEXT    NOT NULL,
    PRIMARY KEY (kind, key, source)
);

-- Where the closing credits of a file start. The file is read again when its size, its date or the reader changed.
CREATE TABLE credits (
    file_id    INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
    own_s      REAL,    -- the time a person set. It wins, and reading the file again leaves it alone
    size       INTEGER, -- the file's size and date when it was read. Null until then
    mtime      INTEGER,
    reader     INTEGER, -- which version of the reader read it (CreditsStore.Reader)
    signs      TEXT,    -- what the read found, as JSON (Credits.CreditsMeasurement). Null for a file with no index
    start_s    REAL,    -- the answer: when, and how it was found. Null when there is none
    method     TEXT,
    confidence TEXT     -- how sure it is: High, Low, or None for no answer. Null until the signs were judged
);
