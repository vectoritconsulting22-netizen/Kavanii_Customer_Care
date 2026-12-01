export function ComingNext({ title, summary }: { title: string; summary: string }) {
  return (
    <>
      <h1>{title}</h1>
      <section className="card coming-next">
        <p>
          <span className="badge warn">Coming next</span>
        </p>
        <p>{summary}</p>
      </section>
    </>
  );
}
