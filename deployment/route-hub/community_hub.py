"""Separate review queue for preview plugins. No items are inserted into legacy resources."""
import json
import time
from fastapi import APIRouter, Depends, HTTPException, Response, UploadFile
from pydantic import BaseModel, Field

from app.auth import require_admin, require_user
from app.community_pack import LIMIT, digest, read_plugin
from app.next_hub import store, plugin_author

router = APIRouter(prefix="/api/next/plugins")


def initialize():
    with store() as db:
        db.executescript("""
        CREATE TABLE IF NOT EXISTS community_authors (
          id TEXT PRIMARY KEY, owner INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS community_versions (
          id TEXT NOT NULL, version TEXT NOT NULL, digest TEXT NOT NULL UNIQUE,
          meta TEXT NOT NULL, state TEXT NOT NULL, submitted INTEGER NOT NULL,
          reason TEXT NOT NULL DEFAULT '', body BLOB NOT NULL, PRIMARY KEY(id,version));
        CREATE TABLE IF NOT EXISTS community_reviews (
          digest TEXT NOT NULL, actor INTEGER NOT NULL, action TEXT NOT NULL, reason TEXT NOT NULL, ts INTEGER NOT NULL);
        """)


def audit(db, sha, uid, state, reason=""):
    db.execute("INSERT INTO community_reviews VALUES (?,?,?,?,?)", (sha, uid, state, reason, int(time.time())))


@router.post("/submit")
def submit(file: UploadFile, user=Depends(require_user)):
    if not plugin_author(user):
        raise HTTPException(403, "社区插件目前仅限受邀作者投稿")
    data = file.file.read(LIMIT + 1)
    try:
        m, p, manifest = read_plugin(data)
    except ValueError as error:
        raise HTTPException(422, str(error)) from error
    key, version, sha = m["id"], m["version"], digest(data)
    uid = user["id"]
    item = {name: m[name] for name in ("id", "version", "title", "author", "description", "minHost")}
    item.update(digest=sha, manifestDigest=manifest, capabilities=p["capabilities"])
    with store() as db:
        db.execute("BEGIN IMMEDIATE")
        db.execute("INSERT OR IGNORE INTO community_authors VALUES (?,?)", (key, uid))
        if db.execute("SELECT owner FROM community_authors WHERE id=?", (key,)).fetchone()[0] != uid:
            raise HTTPException(403, "该插件标识已归属其他作者")
        prior = db.execute("SELECT digest,state FROM community_versions WHERE id=? AND version=?", (key, version)).fetchone()
        if prior:
            if prior["digest"] != sha:
                raise HTTPException(409, "该版本已有不同内容，请提升版本号")
            return dict(prior)
        count = db.execute("""SELECT count(*) FROM community_versions JOIN community_authors USING(id)
                           WHERE owner=? AND state='pending'""", (uid,)).fetchone()[0]
        if count >= 10:
            raise HTTPException(429, "请等待已有投稿完成审核")
        db.execute("""INSERT INTO community_versions (id,version,digest,meta,state,submitted,body)
                      VALUES (?,?,?,?,'pending',?,?)""",
                   (key, version, sha, json.dumps(item, ensure_ascii=False), int(time.time()), data))
        audit(db, sha, uid, "pending")
    return {"digest": sha, "state": "pending"}


@router.get("/submissions")
def submissions(user=Depends(require_user)):
    with store() as db:
        rows = db.execute("""SELECT meta,state,owner,submitted,reason FROM community_versions v
            JOIN community_authors USING(id) WHERE owner=? OR ? ORDER BY v.rowid DESC LIMIT 300""",
            (user["id"], bool(user["is_admin"]))).fetchall()
    return {"canSubmit": plugin_author(user), "items": [
        dict(json.loads(row["meta"]), state=row["state"], owner=row["owner"],
             reason=row["reason"], submitted=row["submitted"]) for row in rows]}


@router.get("/inspect/{sha}")
def inspect(sha: str, user=Depends(require_admin)):
    with store() as db:
        row = db.execute("SELECT id,body FROM community_versions WHERE digest=?", (sha,)).fetchone()
        if not row:
            raise HTTPException(404, "未找到该投稿")
        previous = db.execute("""SELECT body FROM community_versions WHERE id=? AND state='approved'
            AND digest<>? ORDER BY rowid DESC LIMIT 1""", (row["id"], sha)).fetchone()
    def details(data):
        m, p, _ = read_plugin(data)
        return {"manifest": m, "plugin": p}
    return {"current": details(row["body"]), "previous": details(previous["body"]) if previous else None}


class Review(BaseModel):
    state: str
    reason: str = Field(default="", max_length=500)


@router.post("/review/{sha}")
def review(sha: str, body: Review, user=Depends(require_admin)):
    allowed = {"pending": {"approved", "rejected", "blocked"}, "approved": {"withdrawn", "blocked"},
               "withdrawn": {"blocked"}}
    with store() as db:
        db.execute("BEGIN IMMEDIATE")
        row = db.execute("SELECT state,body FROM community_versions WHERE digest=?", (sha,)).fetchone()
        if not row or body.state not in allowed.get(row["state"], set()):
            raise HTTPException(409, "状态已变化，请刷新后重试")
        if body.state == "approved":
            if digest(row["body"]) != sha:
                raise HTTPException(409, "投稿内容已变化")
            read_plugin(row["body"])
        elif not body.reason.strip():
            raise HTTPException(422, "请填写审核原因")
        db.execute("UPDATE community_versions SET state=?,reason=? WHERE digest=?", (body.state, body.reason, sha))
        audit(db, sha, user["id"], body.state, body.reason)
    return {"state": body.state}


@router.get("/catalog")
def catalog():
    packages, blocked = {}, []
    with store() as db:
        for row in db.execute("SELECT id,version,digest,meta,state FROM community_versions WHERE state IN ('approved','blocked')"):
            key = row["id"]
            if row["state"] == "blocked":
                blocked.append({k: row[k] for k in ("id", "version", "digest")})
                continue
            order = tuple(map(int, row["version"].split(".")))
            if key not in packages or order > packages[key][0]:
                packages[key] = (order, json.loads(row["meta"]))
    return {"packages": [item for _, item in packages.values()], "blocked": blocked}


@router.get("/download/{sha}")
def download(sha: str):
    with store() as db:
        row = db.execute("SELECT body FROM community_versions WHERE digest=? AND state='approved'", (sha,)).fetchone()
    if not row or digest(row["body"]) != sha:
        raise HTTPException(404, "版本尚未通过审核或已下架")
    return Response(row["body"], media_type="application/zip",
                    headers={"Content-Disposition": f'attachment; filename="{sha}.zip"'})
