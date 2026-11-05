/// Collected measurements, reported as percentiles.
#[derive(Default)]
pub struct Samples(Vec<u64>);

impl Samples {
    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    pub fn push(&mut self, v: u64) {
        self.0.push(v);
    }

    fn percentile(sorted: &[u64], p: f64) -> u64 {
        sorted[((sorted.len() - 1) as f64 * p).round() as usize]
    }

    fn summary(&self, scale: f64, unit: &str) -> String {
        if self.0.is_empty() {
            return "no samples".into();
        }
        let mut s = self.0.clone();
        s.sort_unstable();
        let f = |v: u64| v as f64 / scale;
        format!(
            "p50 {:.2}{unit}  p95 {:.2}{unit}  max {:.2}{unit}  (n={})",
            f(Self::percentile(&s, 0.5)),
            f(Self::percentile(&s, 0.95)),
            f(*s.last().unwrap()),
            s.len()
        )
    }

    /// Samples are nanoseconds.
    pub fn summary_ms(&self) -> String {
        self.summary(1e6, "ms")
    }

    pub fn summary_raw(&self) -> String {
        self.summary(1.0, "")
    }
}
