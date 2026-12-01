const CHROME_PATCH_VERSIONS_URL =
  'https://googlechromelabs.github.io/chrome-for-testing/latest-patch-versions-per-build.json';

/**
 * Resolves the latest published ChromeDriver version for the same `MAJOR.MINOR.BUILD` as the
 * browser, as the exact browser patch may have no driver of its own.
 * @returns The version, or `undefined` if the lookup fails or has no match.
 */
export async function resolveChromeDriverVersion(browserVersion: string): Promise<string | undefined> {
  const build = browserVersion.split('.').slice(0, 3).join('.');
  try {
    const response = await fetch(CHROME_PATCH_VERSIONS_URL, {signal: AbortSignal.timeout(10_000)});
    if (!response.ok) {
      return undefined;
    }
    const {builds} = (await response.json()) as {builds?: Record<string, {version?: string}>};
    return builds?.[build]?.version;
  } catch {
    return undefined;
  }
}
