"""Local retrieval backends and deterministic ranking."""

import re
from collections import defaultdict

RRF_K = 60


def fuse(*rankings):
    scores = defaultdict(float)
    for ranking in rankings:
        for rank, chunk_id in enumerate(ranking, 1):
            scores[chunk_id] += 1 / (RRF_K + rank)
    return sorted(scores, key=lambda chunk_id: (-scores[chunk_id], chunk_id))


def validate_matrix(matrix, rows, dimension):
    import numpy as np

    if (matrix.shape != (rows, dimension) or not np.isfinite(matrix).all()
            or not np.allclose(np.linalg.norm(matrix, axis=1), 1, atol=1e-5, rtol=0)):
        raise ValueError(f"Expected {rows} unit-normalized {dimension}-dimensional vectors, got {matrix.shape}")


class LaptopSearch:
    def __init__(self, chunks, *, lexical, dimension):
        self.ids = [chunk["id"] for chunk in chunks]
        self.lexical = None
        self.dimension = dimension
        if lexical:
            from rank_bm25 import BM25Okapi

            self.lexical = BM25Okapi([self.terms(chunk["text"]) for chunk in chunks])

    @staticmethod
    def terms(text):
        return re.findall(r"[a-z0-9]+", text.lower())

    def keyword(self, query, limit):
        scores = self.lexical.get_scores(self.terms(query))
        matches = [(chunk_id, score) for chunk_id, score in zip(self.ids, scores, strict=True) if score > 0]
        return [chunk_id for chunk_id, _ in sorted(matches, key=lambda item: (-item[1], item[0]))[:limit]]

    def embeddings(self, matrix):
        validate_matrix(matrix, len(self.ids), self.dimension)
        self.matrix = matrix

    def vector(self, query, limit):
        validate_matrix(query, 1, self.dimension)
        scores = self.matrix @ query[0]
        ranked = sorted(zip(self.ids, scores, strict=True), key=lambda item: (-item[1], item[0]))
        return [chunk_id for chunk_id, _ in ranked[:limit]]


class PostgresSearch:
    """Use only the dedicated local benchmark login and session-local tables."""

    def __init__(self, connection, chunks, *, lexical, dimension):
        self.connection = connection
        self.ids = [chunk["id"] for chunk in chunks]
        self.dimension = dimension
        if lexical:
            connection.execute(
                "CREATE TEMP TABLE retrieval_text (id text PRIMARY KEY, terms tsvector NOT NULL)"
            )
            with connection.cursor() as cursor:
                cursor.executemany("INSERT INTO pg_temp.retrieval_text VALUES (%s, to_tsvector('english', %s))",
                                   [(chunk["id"], chunk["text"]) for chunk in chunks])
            connection.execute("CREATE INDEX ON pg_temp.retrieval_text USING gin (terms)")
            connection.execute("ANALYZE pg_temp.retrieval_text")

    @staticmethod
    def connect(port):
        import psycopg

        conn = psycopg.connect(host="127.0.0.1", hostaddr="127.0.0.1", port=port, dbname="bandup_retrieval_bench",
                               user="bandup_retrieval_bench", password="retrieval-local-only",
                               connect_timeout=3, autocommit=True, application_name="bandup_retrieval_bench",
                               options="-c search_path=pg_catalog,public")
        try:
            server, marker, extension = conn.execute(
                "SELECT version(), pg_catalog.shobj_description(d.oid, 'pg_database'), "
                "(SELECT extversion FROM pg_extension WHERE extname = 'vector') "
                "FROM pg_database AS d WHERE datname = current_database()"
            ).fetchone()
            if marker != "bandup-retrieval-disposable-v1" or extension is None:
                raise ValueError("Expected the marked disposable benchmark database with pgvector")
            return conn, {"server": server, "pgvector": extension}
        except BaseException:
            conn.close()
            raise

    def keyword(self, query, limit):
        # OR the English lexemes so incidental terms do not suppress a natural-language match.
        rows = self.connection.execute(
            """WITH input AS (
                   SELECT COALESCE(string_agg(quote_literal(term), ' | ')::tsquery, ''::tsquery) AS q
                   FROM unnest(tsvector_to_array(to_tsvector('english', %s))) AS terms(term)
               )
               SELECT id FROM pg_temp.retrieval_text CROSS JOIN input
               WHERE terms @@ q ORDER BY ts_rank_cd(terms, q) DESC, id COLLATE "C" LIMIT %s""",
            (query, limit),
        )
        return [row[0] for row in rows]

    @staticmethod
    def vector_literal(row):
        # Nine significant digits round-trip a float32 through pgvector's text input.
        return "[" + ",".join(format(value, ".9g") for value in row) + "]"

    def embeddings(self, matrix):
        validate_matrix(matrix, len(self.ids), self.dimension)
        if self.dimension not in (384, 768):
            raise ValueError("Unexpected pgvector dimension")
        self.connection.execute(f"CREATE TEMP TABLE retrieval_vec (id text PRIMARY KEY, embedding vector({self.dimension}))")
        with self.connection.cursor() as cursor:
            cursor.executemany("INSERT INTO pg_temp.retrieval_vec VALUES (%s, %s::vector)", [
                (chunk_id, self.vector_literal(row)) for chunk_id, row in zip(self.ids, matrix, strict=True)
            ])
        self.connection.execute("ANALYZE pg_temp.retrieval_vec")

    def vector(self, query, limit):
        validate_matrix(query, 1, self.dimension)
        rows = self.connection.execute(
            'SELECT id FROM pg_temp.retrieval_vec ORDER BY embedding <=> %s::vector, id COLLATE "C" LIMIT %s',
            (self.vector_literal(query[0]), limit),
        )
        return [row[0] for row in rows]
