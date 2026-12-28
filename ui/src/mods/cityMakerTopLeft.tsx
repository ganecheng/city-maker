import React, { useState } from "react";
import styles from "./cityMakerTopLeft.module.scss";

export const CityMakerTopLeft = () => {
  const [open, setOpen] = useState(false);

  return (
    <>
      <button
        className={styles.button}
        onClick={() => setOpen(value => !value)}
        title="CityMaker"
      >
        CM
      </button>
      {open && (
        <div className={styles.panel}>
          <div className={styles.title}>CityMaker</div>
          <div className={styles.hint}>自动路网生成功能开发中</div>
        </div>
      )}
    </>
  );
};
