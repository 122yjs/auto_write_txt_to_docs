"""KLEF 공람 요약을 TXT로 보관하고 전용 Google 문서에 추가한다."""

import argparse
import hashlib
import json
import logging
from logging.handlers import RotatingFileHandler
import os
from pathlib import Path
import re
import sys
from tempfile import NamedTemporaryFile
import time


DATA = Path(os.environ["LOCALAPPDATA"])
SOURCE = DATA / "KLEF-Helper" / "summaries.json"
HOME_DIR = DATA / "KLEF-Docs-Sync"
OUTBOX = HOME_DIR / "txt"
DESTINATION = HOME_DIR / "destination.json"
WRITER_ROOT = Path(__file__).resolve().parent.parent
DOCUMENT_TITLE = "K-에듀파인 공람문서 요약"
MARKER = "klef_"
LOG = logging.getLogger("klef_docs_sync")


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def write_atomic(path, value):
    with NamedTemporaryFile(dir=path.parent, delete=False) as temp:
        temp_path = Path(temp.name)
        try:
            temp.write(value.encode("utf-8"))
            temp.close()
            temp_path.replace(path)
        finally:
            temp_path.unlink(missing_ok=True)


def render(doc_number, record):
    fields = [
        ("문서 번호", record.get("documentNumber") or doc_number),
        ("등록연도", record.get("registrationYear")),
        ("제목", record.get("title")),
        ("요약", record["summary"]),
        ("조치", record.get("action")),
        ("기한", record.get("deadline")),
        ("대상", record.get("target")),
    ]
    text = "\n".join(f"{label}: {value.strip()}" for label, value in fields
                     if isinstance(value, str) and value.strip())
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    return re.sub(r"[\x00-\x08\x0b-\x1f\ue000-\uf8ff]", "", text) + "\n"


def export_summaries():
    if not SOURCE.is_file():
        return 0
    exported = 0
    for doc_number, record in read_json(SOURCE)["docs"].items():
        summary = record.get("summary")
        if record.get("error") or not isinstance(summary, str) or not summary.strip():
            continue
        digest = hashlib.sha256(doc_number.encode("utf-8")).hexdigest()
        path = OUTBOX / f"{MARKER}{digest}.txt"
        if not path.exists():
            write_atomic(path, render(doc_number, record))
            exported += 1
    return exported


def google_services():
    from google.oauth2.credentials import Credentials
    from googleapiclient.discovery import build

    sys.path.insert(0, str(WRITER_ROOT))
    from src.auto_write_txt_to_docs import google_auth

    credentials = Credentials.from_authorized_user_file(
        google_auth.TOKEN_FILE_STR, google_auth.SCOPES
    )
    services = {api: build(api, version, credentials=credentials)
                for api, version in (("docs", "v1"), ("drive", "v3"))}
    return google_auth, services


def create_destination(auth, services):
    created = auth.create_google_document(LOG.info, DOCUMENT_TITLE, services)
    if not created or not created.get("id"):
        raise RuntimeError("Google 문서를 만들지 못했습니다.")
    path = {"document_id": created["id"]}
    write_atomic(DESTINATION, json.dumps(path, ensure_ascii=False) + "\n")
    return created["id"]


def require_private(drive, document_id):
    permissions = drive.permissions().list(
        fileId=document_id, fields="nextPageToken,permissions(type,role)", pageSize=100
    ).execute()
    if permissions.get("nextPageToken") or permissions.get("permissions") != [
        {"type": "user", "role": "owner"}
    ]:
        raise RuntimeError("대상 문서가 소유자만 접근할 수 있는 상태가 아니어서 전송을 중지했습니다.")


def sync_outbox(services, document_id, acknowledged):
    pending = [path for path in OUTBOX.glob(f"{MARKER}*.txt") if path.stem not in acknowledged]
    if not pending:
        return 0
    require_private(services["drive"], document_id)
    docs = services["docs"].documents()
    doc = docs.get(
        documentId=document_id, fields="revisionId,body(content(endIndex)),namedRanges"
    ).execute()
    acknowledged.update(doc.get("namedRanges", {}))
    cursor = doc["body"]["content"][-1]["endIndex"] - 1
    requests = []
    sent = []
    for path in pending:
        if path.stem in acknowledged:
            continue
        content = "\n" + path.read_text(encoding="utf-8")
        end = cursor + len(content.encode("utf-16-le")) // 2
        requests.extend([
            {"insertText": {"location": {"index": cursor}, "text": content}},
            {"createNamedRange": {"name": path.stem,
                                  "range": {"startIndex": cursor, "endIndex": end}}},
        ])
        cursor = end
        sent.append(path.stem)
    if requests:
        docs.batchUpdate(documentId=document_id, body={
            "writeControl": {"requiredRevisionId": doc["revisionId"]},
            "requests": requests,
        }).execute()
        acknowledged.update(sent)
    return len(sent)


def run(options):
    OUTBOX.mkdir(parents=True, exist_ok=True)
    handler = RotatingFileHandler(HOME_DIR / "sync.log", maxBytes=256_000,
                                  backupCount=1, encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(message)s"))
    LOG.addHandler(handler)
    LOG.setLevel(logging.INFO)

    auth, services = google_services()
    if options.create and not DESTINATION.exists():
        document_id = create_destination(auth, services)
    else:
        document_id = read_json(DESTINATION)["document_id"]
    acknowledged = set()
    last_source = None
    LOG.info("공람 요약 동기화 시작")
    while True:
        try:
            stat = SOURCE.stat() if SOURCE.is_file() else None
            stamp = (stat.st_mtime_ns, stat.st_size) if stat else None
            if stamp != last_source:
                exported = export_summaries()
                last_source = stamp
                if exported:
                    LOG.info("TXT 저장: %d건", exported)
            sent = sync_outbox(services, document_id, acknowledged)
            if sent:
                LOG.info("Google Docs 추가: %d건", sent)
            if not options.watch:
                print(json.dumps({"document_id": document_id, "added": sent,
                                  "total": len(acknowledged)}, ensure_ascii=False))
                return
        except (OSError, ValueError, RuntimeError) as error:
            LOG.warning("다음 시도까지 대기: %s", type(error).__name__)
            if not options.watch:
                raise
            time.sleep(60)
        except Exception as error:
            from google.auth.exceptions import GoogleAuthError
            from googleapiclient.errors import HttpError

            if not isinstance(error, (GoogleAuthError, HttpError)) or not options.watch:
                raise
            status = error.resp.status if isinstance(error, HttpError) else "인증"
            LOG.warning("Google 연동 재시도 대기: %s", status)
            time.sleep(60)
        time.sleep(15)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--create", action="store_true", help="전용 문서를 처음 만들고 동기화")
    mode.add_argument("--watch", action="store_true", help="새 요약을 계속 동기화")
    run(parser.parse_args())
