/**
 * Minimal zero-dependency SignalR JSON WebSocket client for ASP.NET Core SignalR.
 */
(function (global) {
  const RS = String.fromCharCode(0x1e);

  class SignalRLite {
    constructor(hubPath, pinProvider) {
      this.hubPath = hubPath;
      this.pinProvider = pinProvider;
      this.handlers = new Map();
      this.pending = new Map();
      this.invId = 0;
      this.ws = null;
      this.closedByUser = false;
      this.retryMs = 1000;
      this.onStateChange = null;
    }

    on(eventName, fn) {
      if (!this.handlers.has(eventName)) {
        this.handlers.set(eventName, []);
      }
      this.handlers.get(eventName).push(fn);
    }

    async start() {
      this.closedByUser = false;
      await this._connect();
    }

    async _connect() {
      if (this.closedByUser) return;
      try {
        const pin = this.pinProvider ? this.pinProvider() : "";
        const headers = pin ? { "X-TabDeck-Pin": pin } : {};
        const negRes = await fetch(`${this.hubPath}/negotiate?negotiateVersion=1`, {
          method: "POST",
          headers
        });

        if (!negRes.ok) {
          throw new Error(`Negotiate failed (${negRes.status})`);
        }

        const negData = await negRes.json();
        const proto = location.protocol === "https:" ? "wss:" : "ws:";
        const tokenParam = negData.connectionToken
          ? `id=${encodeURIComponent(negData.connectionToken)}`
          : "";
        const pinParam = pin ? `&pin=${encodeURIComponent(pin)}` : "";
        const wsUrl = `${proto}//${location.host}${this.hubPath}?${tokenParam}${pinParam}`;

        this.ws = new WebSocket(wsUrl);

        this.ws.onopen = () => {
          this.ws.send(JSON.stringify({ protocol: "json", version: 1 }) + RS);
        };

        this.ws.onmessage = (evt) => {
          const frames = String(evt.data).split(RS).filter(Boolean);
          for (const raw of frames) {
            let msg;
            try {
              msg = JSON.parse(raw);
            } catch {
              continue;
            }

            // Handshake ack
            if (!msg.type && Object.keys(msg).length === 0) {
              this.retryMs = 1000;
              if (this.onStateChange) this.onStateChange(true);
              continue;
            }

            if (msg.type === 1 && msg.target) {
              const fns = this.handlers.get(msg.target) || [];
              for (const fn of fns) {
                fn(...(msg.arguments || []));
              }
            } else if (msg.type === 3 && msg.invocationId) {
              const p = this.pending.get(msg.invocationId);
              if (p) {
                this.pending.delete(msg.invocationId);
                if (msg.error) p.reject(new Error(msg.error));
                else p.resolve(msg.result);
              }
            } else if (msg.type === 6) {
              if (this.ws && this.ws.readyState === WebSocket.OPEN) {
                this.ws.send(JSON.stringify({ type: 6 }) + RS);
              }
            }
          }
        };

        this.ws.onclose = () => {
          if (this.onStateChange) this.onStateChange(false);
          for (const [, p] of this.pending) {
            p.reject(new Error("Conexão SignalR encerrada."));
          }
          this.pending.clear();
          if (!this.closedByUser) {
            setTimeout(() => this._connect(), this.retryMs);
            this.retryMs = Math.min(this.retryMs * 1.5, 8000);
          }
        };

        this.ws.onerror = () => {
          // Handled by onclose reconnect loop
        };
      } catch {
        if (this.onStateChange) this.onStateChange(false);
        if (!this.closedByUser) {
          setTimeout(() => this._connect(), this.retryMs);
          this.retryMs = Math.min(this.retryMs * 1.5, 8000);
        }
      }
    }

    invoke(target, ...args) {
      if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
        return Promise.reject(new Error("WebSocket offline"));
      }
      const id = String(++this.invId);
      return new Promise((resolve, reject) => {
        this.pending.set(id, { resolve, reject });
        this.ws.send(JSON.stringify({
          type: 1,
          invocationId: id,
          target,
          arguments: args
        }) + RS);
      });
    }
  }

  global.SignalRLite = SignalRLite;
})(window);
